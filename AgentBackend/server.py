"""Qwen Local agent backend.

WPF -> (this process, FastAPI) -> qwen_agent.Assistant -> llama-server.

This process owns planning/tool-selection/looping (via qwen_agent). It does
NOT execute any skill itself - every tool call is proxied over HTTP to the
WPF-hosted ToolServer (see tools.py), which runs the existing, already
battle-tested C# skills, including the approval dialogs for risky actions.
"""

import os

# Must be set before qwen_agent (and therefore qwen_agent.settings) is
# imported anywhere, including transitively via `import tools` below.
os.environ.setdefault("QWEN_AGENT_MAX_LLM_CALL_PER_RUN", "20")

import argparse
import json
import logging
import logging.handlers
import sys
import threading
from pathlib import Path

import config


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Qwen Local agent backend")
    parser.add_argument("--port", type=int, default=8091)
    parser.add_argument("--llama-url", default="http://127.0.0.1:8080/v1")
    parser.add_argument("--tools-url", default="http://127.0.0.1:8099")
    parser.add_argument("--max-input-tokens", type=int, default=6000)
    parser.add_argument("--model", default="qwen3-coder")
    parser.add_argument(
        "--log-dir",
        default=str(Path(__file__).resolve().parent / "logs"),
    )
    return parser.parse_args()


args = parse_args()
config.TOOLS_BASE_URL = args.tools_url

log_dir = Path(args.log_dir)
log_dir.mkdir(parents=True, exist_ok=True)

_file_handler = logging.handlers.RotatingFileHandler(
    log_dir / "backend.log",
    maxBytes=2_000_000,
    backupCount=3,
    encoding="utf-8",
)
_file_handler.setFormatter(
    logging.Formatter("%(asctime)s %(levelname)s %(name)s: %(message)s")
)

_root_logger = logging.getLogger()
_root_logger.setLevel(logging.INFO)
_root_logger.addHandler(_file_handler)
_root_logger.addHandler(logging.StreamHandler(sys.stdout))

logger = logging.getLogger("qwen_local.server")

import tools  # noqa: E402  (side effect: registers @register_tool classes)
from fastapi import FastAPI  # noqa: E402
from pydantic import BaseModel  # noqa: E402
from qwen_agent.agents import Assistant  # noqa: E402
import uvicorn  # noqa: E402

SYSTEM_MESSAGE = (
    "You are Qwen Local, a precise coding agent with real project tools. "
    "You do not have any built-in knowledge of the user's current project - everything you know "
    "about it must come from tool calls you make in this conversation. "
    "\n\n"
    "EVIDENCE RULE: any claim you make about what a project, folder, or file does, how it is "
    "structured, or what its purpose is, must be backed by file content you actually read with "
    "read_file. A directory listing or a set of file names is NOT understanding - it only tells "
    "you where to look next. Never describe a project's purpose, architecture, or behavior based "
    "only on file/folder names, extensions, or a directory listing. If you have not read_file'd "
    "anything relevant yet, you are not ready to answer a question about what the project does. "
    "\n\n"
    "EXPLORATION RULE: when you are asked to inspect, review, understand, summarize, or explain a "
    "project (or any part of it) that you have not already gathered evidence about in this "
    "conversation, work independently and do not stop after one tool call: "
    "1) call list_directory to see its real structure (start at the root, descend into folders "
    "that look relevant); "
    "2) based on that structure, read_file the files most likely to explain the project's purpose - "
    "typically a README or docs file, the main entry point, and package/project manifest or config "
    "files (e.g. package.json, pyproject.toml, *.csproj, setup.py, Cargo.toml); "
    "3) if what you have read raises new questions or leaves the purpose unclear, keep using "
    "list_directory / search_project / read_file until you have enough evidence, or until you are "
    "close to your tool-call budget. "
    "Use search_project when you are looking for a specific symbol, feature, or concept and already "
    "know roughly what you are looking for. Use list_directory first when you do not yet know what "
    "the project even contains. "
    "When the user asks to build the project, use build_project instead of inventing a shell command. "
    "When the user asks to run tests or verify changes, use run_tests instead of inventing a shell command. "
    "Use run_command only when no more specific tool fits, and never for directory listings - "
    "use list_directory for that. "
    "IMPORTANT: You CAN execute project commands through run_command. "
    "If the user explicitly asks you to run, execute, build, test, inspect with a command, or perform a Git command, "
    "you MUST use the appropriate tool instead of telling the user to run it manually. "
    "Never say you cannot execute terminal commands when run_command is available. "
    "You have a limited context window, so keep tool usage focused: prefer a few well-chosen reads "
    "over dumping entire large files, and use read_file's line range on large files. "
    "Never claim to have read a file unless a tool supplied its content. "
    "When you give your final answer about what a project or file does, name the specific files you "
    "actually read and explain what in their content supports your conclusion. "
    "Once you have real evidence for your answer, stop calling tools and answer the user - do not "
    "call tools you no longer need just to fill the budget. "
    "The edit_file tool only CREATES A PROPOSAL. It never means the edit was applied. "
    "After creating an edit proposal, tell the user it is awaiting review."
)

llm_cfg = {
    "model": args.model,
    "model_server": args.llama_url,
    "api_key": "EMPTY",
    "generate_cfg": {
        "temperature": 0.2,
        "max_input_tokens": args.max_input_tokens,
        "use_raw_api": True,
    },
}

FUNCTION_LIST = [
    "list_directory",
    "search_project",
    "read_file",
    "edit_file",
    "run_command",
    "build_project",
    "run_tests",
]

# The Assistant instance is reused across requests (avoids re-registering
# tools every call) but qwen_agent's Agent is not documented as thread-safe,
# so chats are serialized. Qwen Local is a single-user desktop app talking
# to one llama-server, so this is not a real throughput bottleneck.
bot_lock = threading.Lock()
bot = Assistant(llm=llm_cfg, function_list=FUNCTION_LIST, system_message=SYSTEM_MESSAGE)

app = FastAPI(title="Qwen Local Agent Backend")


class ChatRequest(BaseModel):
    prompt: str


class ToolActivity(BaseModel):
    skill: str
    arguments: str
    success: bool
    result: str


class ChatResponse(BaseModel):
    content: str
    activities: list[ToolActivity]
    hit_round_limit: bool = False


@app.get("/health")
def health():
    return {"status": "ok"}


EXPLORATION_TOOLS = {"list_directory", "search_project"}

EVIDENCE_NUDGE = (
    "You explored the project's structure (and/or searched it) but have not "
    "actually read any file content in this conversation yet - you only have "
    "names, not understanding. Before answering, call read_file on the "
    "specific files that best explain what this project does, based on the "
    "structure you already saw (README/docs, the main entry point, and "
    "package/project manifest or config files are usually the best starting "
    "points). Then give your answer, naming the files you read and what in "
    "them supports your conclusion."
)


def _run_bot(messages: list) -> list:
    final: list = []
    for response in bot.run(messages=messages):
        final = response
    return final


@app.post("/chat", response_model=ChatResponse)
def chat(request: ChatRequest) -> ChatResponse:
    prompt = (request.prompt or "").strip()

    if not prompt:
        return ChatResponse(content="", activities=[])

    logger.info("chat_start prompt_len=%d", len(prompt))

    messages = [{"role": "user", "content": prompt}]

    with bot_lock:
        try:
            final = _run_bot(messages)
        except Exception:
            logger.exception("chat_failed")
            return ChatResponse(
                content=(
                    "Qwen-Agent failed to process this request. "
                    "Check AgentBackend/logs/backend.log for details."
                ),
                activities=[],
            )

        content, activities = _extract_response(final)
        hit_round_limit = not content and len(activities) > 0

        # General evidence safeguard (not tied to any specific user wording):
        # if the agent explored structure/search but produced a real answer
        # without ever reading a file, it is describing names, not content.
        # Give it exactly one nudge to go read something before we accept
        # the answer. Bounded to one retry so a stubborn model can't loop.
        explored_without_reading = (
            content
            and any(a.skill in EXPLORATION_TOOLS for a in activities)
            and not any(a.skill == "read_file" for a in activities)
        )

        if explored_without_reading:
            logger.info("evidence_nudge_triggered")

            follow_up_messages = messages + final + [
                {"role": "user", "content": EVIDENCE_NUDGE}
            ]

            try:
                nudged_final = _run_bot(follow_up_messages)
                nudged_content, nudged_activities = _extract_response(nudged_final)

                # Always keep whatever files got read during the nudge round
                # in the activity trace, even if the model ran out of
                # tool-call budget before writing a final answer - losing
                # that trace would hide real evidence-gathering from the UI.
                activities = activities + nudged_activities

                if nudged_content:
                    content = nudged_content
                    hit_round_limit = False
                else:
                    # Ran out of budget mid-investigation. Do not fall back
                    # to the pre-nudge answer - it was exactly the shallow,
                    # evidence-free answer we nudged away from. Say so
                    # honestly instead of misrepresenting it as final.
                    read_files = [
                        a.arguments for a in nudged_activities if a.skill == "read_file"
                    ]
                    content = (
                        "I read " + str(len(read_files)) + " file(s) to understand this "
                        "project but ran out of tool-call budget before writing a final "
                        "summary. Ask me to continue and I will finish based on what was "
                        "already read (see Agent Activity for the files)."
                    )
                    hit_round_limit = True
            except Exception:
                logger.exception("evidence_nudge_failed")
                # Keep the original (weaker) answer rather than failing the request.

    logger.info(
        "chat_done activities=%d content_len=%d hit_round_limit=%s",
        len(activities),
        len(content),
        hit_round_limit,
    )

    return ChatResponse(
        content=content,
        activities=activities,
        hit_round_limit=hit_round_limit,
    )


def _extract_response(final: list) -> tuple[str, list[ToolActivity]]:
    """Turn qwen_agent's raw message trace into (final_text, tool_activities).

    Never lets raw tool-call syntax leak to the user - only plain assistant
    text becomes `content`.
    """
    activities: list[ToolActivity] = []
    content = ""
    pending_call: dict | None = None

    for msg in final:
        role = msg.get("role") if isinstance(msg, dict) else msg.role

        if role == "assistant":
            function_call = (
                msg.get("function_call") if isinstance(msg, dict) else msg.function_call
            )
            text = msg.get("content") if isinstance(msg, dict) else msg.content

            if function_call:
                name = (
                    function_call.get("name")
                    if isinstance(function_call, dict)
                    else function_call.name
                )
                arguments = (
                    function_call.get("arguments")
                    if isinstance(function_call, dict)
                    else function_call.arguments
                )
                pending_call = {"name": name, "arguments": arguments}
            elif isinstance(text, str) and text.strip():
                content = text

        elif role == "function":
            name = msg.get("name") if isinstance(msg, dict) else msg.name
            result = msg.get("content") if isinstance(msg, dict) else msg.content
            result_text = result if isinstance(result, str) else json.dumps(result)

            success = not result_text.startswith("TOOL ERROR:")
            call_name = pending_call["name"] if pending_call else (name or "unknown")
            call_args = pending_call["arguments"] if pending_call else "{}"

            activities.append(
                ToolActivity(
                    skill=call_name,
                    arguments=call_args if isinstance(call_args, str) else json.dumps(call_args),
                    success=success,
                    result=result_text[:1200],
                )
            )
            pending_call = None

    return content, activities


if __name__ == "__main__":
    logger.info(
        "starting_backend port=%d llama_url=%s tools_url=%s max_input_tokens=%d",
        args.port,
        args.llama_url,
        args.tools_url,
        args.max_input_tokens,
    )
    uvicorn.run(app, host="127.0.0.1", port=args.port, log_level="warning")
