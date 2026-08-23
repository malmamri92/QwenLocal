"""Qwen-Agent tool wrappers.

Every tool here is intentionally a thin proxy: it does zero real work itself.
It just POSTs the model's arguments to the WPF-hosted ToolServer, which runs
the actual (already existing, already tested) C# skill â€” including the
approval dialogs for edit_file / run_command. This keeps exactly one
implementation of each skill (the C# one) instead of duplicating logic here.
"""

import logging

import requests

import config
from qwen_agent.tools.base import BaseTool, register_tool

logger = logging.getLogger("qwen_local.tools")


def _call_tool_server(name: str, params: dict) -> str:
    url = f"{config.TOOLS_BASE_URL.rstrip('/')}/tools/{name}"

    try:
        response = requests.post(
            url,
            json=params,
            timeout=config.TOOL_TIMEOUT_SECONDS,
        )
    except requests.RequestException as exc:
        logger.error("tool_server_unreachable tool=%s error=%s", name, exc)
        return f"TOOL ERROR: could not reach the local tool server ({exc})."

    try:
        payload = response.json()
    except ValueError:
        logger.error("tool_server_bad_response tool=%s status=%s", name, response.status_code)
        return f"TOOL ERROR: tool server returned a non-JSON response (HTTP {response.status_code})."

    if not payload.get("success"):
        error = payload.get("error") or "unknown error"
        logger.warning("tool_failed tool=%s error=%s", name, error)
        return f"TOOL ERROR: {error}"

    return payload.get("output", "")


@register_tool("list_directory")
class ListDirectoryTool(BaseTool):
    description = (
        "Inspect any opened folder. Default summary mode returns exact immediate "
        "file count, folder count, total immediate file size, and file-type counts "
        "WITHOUT dumping file names. For simple questions about file counts, sizes, "
        "or types, call this once in summary mode and answer immediately. "
        "Use browse mode only when actual names or structure are required."
    )

    parameters = {
        "type": "object",
        "properties": {
            "path": {
                "type": "string",
                "description": 'Folder path relative to the opened root. Use "" for root.',
            },
            "mode": {
                "type": "string",
                "enum": ["summary", "browse"],
                "description": "Defaults to summary. Use browse only when names are needed.",
            },
            "max_depth": {
                "type": "integer",
                "description": "Browse depth. Defaults to 1, cannot exceed 3.",
            },
        },
        "required": [],
    }

    def call(self, params, **kwargs) -> str:
        args = self._verify_json_format_args(params)

        if "mode" not in args:
            args["mode"] = "summary"

        return _call_tool_server("list_directory", args)

@register_tool("search_project")
class SearchProjectTool(BaseTool):
    description = (
        "Search the current project's index. Returns a small set of relevant "
        "code/text excerpts. Use this before read_file when you do not know "
        "the exact file."
    )
    parameters = {
        "type": "object",
        "properties": {
            "query": {
                "type": "string",
                "description": "Specific code symbol, feature, error, file purpose, or concept to search for",
            },
            "limit": {
                "type": "integer",
                "description": "Number of search results. Usually 3 or 4.",
            },
        },
        "required": ["query"],
    }

    def call(self, params, **kwargs) -> str:
        args = self._verify_json_format_args(params)
        return _call_tool_server("search_project", args)


@register_tool("read_file")
class ReadFileTool(BaseTool):
    description = (
        "Read a limited range of lines from a text/source file in the current "
        "project. Never use this to dump a large whole file."
    )
    parameters = {
        "type": "object",
        "properties": {
            "path": {
                "type": "string",
                "description": "File path relative to the current project root",
            },
            "start_line": {
                "type": "integer",
                "description": "1-based first line to read. Defaults to 1.",
            },
            "line_count": {
                "type": "integer",
                "description": "How many lines to read. Defaults to 120 and cannot exceed 160.",
            },
        },
        "required": ["path"],
    }

    def call(self, params, **kwargs) -> str:
        args = self._verify_json_format_args(params)
        return _call_tool_server("read_file", args)


@register_tool("edit_file")
class EditFileTool(BaseTool):
    description = (
        "Propose a safe targeted text replacement inside a project file. This "
        "tool does NOT write the file. The user must review and approve the edit."
    )
    parameters = {
        "type": "object",
        "properties": {
            "path": {
                "type": "string",
                "description": "File path relative to the current project root",
            },
            "old_text": {
                "type": "string",
                "description": "Exact existing text to replace. Keep it specific enough to uniquely identify the intended section.",
            },
            "new_text": {
                "type": "string",
                "description": "Replacement text",
            },
        },
        "required": ["path", "old_text", "new_text"],
    }

    def call(self, params, **kwargs) -> str:
        args = self._verify_json_format_args(params)
        return _call_tool_server("edit_file", args)


@register_tool("run_command")
class RunCommandTool(BaseTool):
    description = (
        "Run an explicit development command inside the current project. Use "
        "when no more specific tool exists. Requires user approval unless the "
        "current permission mode allows it automatically."
    )
    parameters = {
        "type": "object",
        "properties": {
            "command": {
                "type": "string",
                "description": "Exact command to execute",
            },
        },
        "required": ["command"],
    }

    def call(self, params, **kwargs) -> str:
        args = self._verify_json_format_args(params)
        return _call_tool_server("run_command", args)


@register_tool("build_project")
class BuildProjectTool(BaseTool):
    description = (
        "Detect the current project's build system and build it. Prefer this "
        "tool over manually inventing build commands."
    )
    parameters = {
        "type": "object",
        "properties": {},
        "required": [],
    }

    def call(self, params, **kwargs) -> str:
        return _call_tool_server("build_project", {})


@register_tool("run_tests")
class RunTestsTool(BaseTool):
    description = (
        "Detect and run the project's available automated tests. Prefer this "
        "tool over manually guessing test commands."
    )
    parameters = {
        "type": "object",
        "properties": {},
        "required": [],
    }

    def call(self, params, **kwargs) -> str:
        return _call_tool_server("run_tests", {})


