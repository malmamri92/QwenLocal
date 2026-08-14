"""Runtime configuration shared by tools.py and server.py.

Populated once from CLI args in server.py's __main__ block, before the
Assistant/tool instances are constructed. Kept as plain module state (not a
class) so tools.py can just `import config` and read the current value.
"""

TOOLS_BASE_URL: str = "http://127.0.0.1:8099"
"""Base URL of the WPF-hosted ToolServer that actually executes skills."""

TOOL_TIMEOUT_SECONDS: float = 180.0
"""Generous timeout: run_command/build/tests can legitimately take minutes,
and command approval may wait on the user."""
