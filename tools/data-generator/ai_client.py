import os

from dotenv import load_dotenv
from pydantic import BaseModel, ValidationError

load_dotenv()

DEFAULT_MODELS = {
    "gemini": "gemini-3.8-flash",
    "claude": "claude-sonnet-5-5",
}


def generate(prompt: str, schema: type[BaseModel], provider: str, model: str | None = None,
             temperature: float = 0.2, max_tokens: int = 32000) -> BaseModel:
    model = model or DEFAULT_MODELS[provider]
    if provider == "gemini":
        return _gemini(prompt, schema, model, temperature, max_tokens)
    if provider == "claude":
        return _claude(prompt, schema, model, temperature, max_tokens)
    raise ValueError(f"Unknown provider: {provider}")


def _gemini(prompt, schema, model, temperature, max_tokens):
    from google import genai
    from google.genai import types

    client = genai.Client(api_key=os.environ["GEMINI_API_KEY"])
    response = client.models.generate_content(
        model=model,
        contents=prompt,
        config=types.GenerateContentConfig(
            response_mime_type="application/json",
            response_schema=schema,
            temperature=temperature,
            max_output_tokens=max_tokens,
        ),
    )
    return schema.model_validate_json(response.text)


def _claude(prompt, schema, model, temperature, max_tokens):
    import anthropic

    client = anthropic.Anthropic(api_key=os.environ["ANTHROPIC_API_KEY"])
    try:
        response = client.messages.parse(
            model=model,
            max_tokens=max_tokens,
            messages=[{"role": "user", "content": prompt}],
            output_format=schema,
            timeout=900.0,
        )
    except ValidationError as error:
        raise RuntimeError("Claude returned incomplete JSON (output cut off), use a smaller batch "
                           "or raise --max-tokens") from error
    if response.stop_reason == "max_tokens":
        raise RuntimeError("Response was cut off (max_tokens), raise --max-tokens")
    usage = response.usage
    print(f"Claude usage: {usage.input_tokens} input, {usage.output_tokens} output tokens")
    return response.parsed_output
