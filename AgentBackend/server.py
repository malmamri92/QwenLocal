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
os.environ.setdefault("QWEN_AGENT_MAX_LLM_CALL_PER_RUN", "8")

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
    "When the user asks to build the project, use build_project instead of inventing a shell command. "
    "When the user asks to run tests or verify changes, use run_tests instead of inventing a shell command. "
    "Use run_command only when no more specific tool fits. "
    "IMPORTANT: You CAN execute project commands through run_command. "
    "If the user explicitly asks you to run, execute, build, test, inspect with a command, or perform a Git command, "
    "you MUST use the appropriate tool instead of telling the user to run it manually. "
    "Never say you cannot execute terminal commands when run_command is available. "
    "You have a limited context window, so keep tool usage focused. "
    "Use search_project first when you do not know the exact file. "
    "Use read_file only on the relevant file and only the line range you need. "
    "Never dump entire large files. "
    "Never claim to have read a file unless a tool supplied its content. "
    "When enough evidence is available, stop calling tools and answer the user. "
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


@app.post("/chat", response_model=ChatResponse)
def chat(request: ChatRequest) -> ChatResponse:
    prompt = (request.prompt or "").strip()

    if not prompt:
        return ChatResponse(content="", activities=[])

    logger.info("chat_start prompt_len=%d", len(prompt))

    messages = [{"role": "user", "content": prompt}]

    with bot_lock:
        final: list = []
        try:
            for response in bot.run(messages=messages):
                final = response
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
