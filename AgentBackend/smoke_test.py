from qwen_agent.agents import Assistant

llm_cfg = {
    "model": "qwen3-coder",
    "model_server": "http://127.0.0.1:8080/v1",
    "api_key": "EMPTY",
    "generate_cfg": {
        "temperature": 0.2,
        "max_input_tokens": 7000,
        "use_raw_api": True
    }
}

bot = Assistant(
    llm=llm_cfg,
    system_message="You are Qwen Local. Reply concisely."
)

messages = [
    {
        "role": "user",
        "content": "Reply with exactly: QWEN_AGENT_OK"
    }
]

final = None

for response in bot.run(messages=messages):
    final = response

print(final)
