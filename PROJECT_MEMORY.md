# Qwen Local - Project Memory

## Product goal

Qwen Local is a Windows desktop application for chatting with local AI models and using them against a user-selected project. The paid product must be independent: each customer chooses their own local model, runner, and settings. The application must not depend on the developer's computer or a developer-owned server.

## Current architecture

- WPF application targeting .NET 8 (`QwenLocal.csproj`).
- Local llama.cpp mode starts a customer-selected `llama-server.exe` with a customer-selected `.gguf` model.
- OpenAI-compatible mode connects only to a local endpoint on `localhost`, `127.0.0.1`, or `::1`.
- C# owns project tools and approval dialogs.
- Python `AgentBackend` uses Qwen-Agent for planning and proxies tool calls to the C# `ToolServer`.
- Project indexing uses SQLite and stays on the local machine.

## Completed in this work

- Added first-run model setup window.
- Added persistent settings under `%LocalAppData%\QwenLocal\settings.json`.
- Removed the developer-specific `C:\llama.cpp` assumption.
- Added local OpenAI-compatible endpoint support.
- Added local endpoint health/model discovery through `/v1/models`.
- Normalized `/v1` URLs to prevent duplicate `/v1/v1` requests.
- Added Arabic customer setup documentation.
- Deferred ToolServer/AgentBackend startup until project-agent features are used.
- Added local GGUF model listing with file-size display and direct selection; no download behavior.
- Added llama.cpp performance settings: context size, GPU layers, and Flash Attention.
- Added approximate model memory and free-disk estimates before launch; explicitly not a VRAM measurement.
- Added model-list refresh and GGUF extension validation before saving llama.cpp settings.
- Added release hygiene rules, release checklist, and automated `scripts/verify-release.ps1`.
- Added saved profile loading/switching and basic chat save/open as TXT or Markdown.
- Added offline local-provider contract smoke test and self-contained Portable publish verification.
- Verified .NET build and Python syntax without loading a model.

## Invariants

1. Never ship or rely on a developer machine path, model, process, or endpoint.
2. Never send project files, prompts, or chat history to a remote service by default.
3. Keep file edits and command execution behind the existing C# approval boundary.
4. Do not claim a model works without a real local runtime test.
5. Preserve unrelated user changes in the working tree.
6. Normal chat must not require the project-agent runtime to start.

## Next development slices

1. Add a proper provider abstraction and customer-facing model profiles.
2. Defer AgentBackend startup until project-agent features are actually needed.
3. Add release packaging that excludes development logs, backups, `bin`, and `obj`.
4. Add focused tests for settings migration, local endpoint validation, and API URL construction.
5. Prepare a signed installer and test on a clean Windows machine.

## Verification baseline

Use from the project directory:

```powershell
dotnet build QwenLocal.csproj --no-restore
& '.\AgentBackend\.venv\Scripts\python.exe' -m py_compile AgentBackend\server.py AgentBackend\tools.py AgentBackend\config.py
```

The first-run smoke test must confirm that no `llama-server` process starts when settings are missing.
