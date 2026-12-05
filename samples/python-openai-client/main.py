"""Minimal Python client: only the base URL and key change.

    pip install -r requirements.txt
    python main.py
"""

import os

from openai import OpenAI

client = OpenAI(
    base_url=os.environ.get("TOKENGATE_BASE_URL", "http://localhost:8080/v1"),
    api_key=os.environ.get("TOKENGATE_API_KEY", "tg_live_dev_only_change_me"),
)

model = os.environ.get("TOKENGATE_MODEL", "tg-auto")

response = client.chat.completions.create(
    model=model,
    messages=[{"role": "user", "content": "In one sentence, what does an LLM gateway do?"}],
)

print(response.choices[0].message.content)

print("\nStreaming:")
stream = client.chat.completions.create(
    model=model,
    messages=[{"role": "user", "content": "Count from one to five."}],
    stream=True,
)
for chunk in stream:
    if chunk.choices and chunk.choices[0].delta.content:
        print(chunk.choices[0].delta.content, end="", flush=True)
print()
