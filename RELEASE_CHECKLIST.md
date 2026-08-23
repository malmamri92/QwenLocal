# Qwen Local Release Checklist

## Before packaging

- [ ] Run `dotnet build QwenLocal.csproj --no-restore` with 0 warnings and 0 errors.
- [ ] Run the AgentBackend Python syntax check.
- [ ] Confirm no developer paths, remote endpoints, telemetry, or private tokens are present.
- [ ] Confirm `bin`, `obj`, `.venv`, logs, backups, and temporary artifacts are excluded.
- [ ] Test first launch without settings: setup window appears and no model process starts.
- [ ] Test llama.cpp with a customer-selected executable and GGUF model.
- [ ] Test one local OpenAI-compatible provider using `/v1/models` and `/v1/chat/completions`.
- [ ] Test on a clean Windows machine.

## Package contents

- QwenLocal executable and .NET runtime files.
- AgentBackend runtime required by project-agent features.
- Customer documentation.
- No customer or developer model files.
- No development logs or source backups.

## Privacy gate

The release must communicate only with the local customer-selected model endpoint and the local C# tool server. No cloud endpoint is required.
