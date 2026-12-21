import os
from collections import Counter

from dotenv import load_dotenv
from pydantic import BaseModel, ValidationError

load_dotenv()

DEFAULT_MODELS = {
    "gemini": "gemini-3.8-flash",
    "claude": "claude-sonnet-5-5",
}

USAGE: dict[str, Counter] = {}
REQUEST_TIMEOUT_SECONDS = 600


def generate(prompt: str, schema: type[BaseModel], provider: str, model: str | None = None,
             temperature: float = 0.2, max_tokens: int = 32000, effort: str | None = None) -> BaseModel:
    model = model or DEFAULT_MODELS[provider]
    if provider == "gemini":
        return _gemini(prompt, schema, model, temperature, max_tokens, effort)
    if provider == "claude":
        return _claude(prompt, schema, model, max_tokens, effort)
    raise ValueError(f"Unknown provider: {provider}")


def _record(model: str, input_tokens: int, output_tokens: int):
    usage = USAGE.setdefault(model, Counter())
    usage["calls"] += 1
    usage["input"] += input_tokens
    usage["output"] += output_tokens
    print(f"{model} usage: {input_tokens} input, {output_tokens} output tokens")


def usage_summary() -> str:
    lines = []
    for model, u in USAGE.items():
        cost = estimated_cost(model, u["input"], u["output"])
        price = f", ~${cost:.2f} if paid" if cost is not None else ""
        lines.append(f"{model}: {u['calls']} calls, {u['input']} input, {u['output']} output tokens{price}")
    return "\n".join(lines)


def submit_gemini_batch(model: str, prompts: list[str], schema, max_tokens: int, effort: str | None,
                        display_name: str) -> str:
    from google.genai import types

    config = gemini_config(schema, model, 0.2, max_tokens, effort)
    requests = [types.InlinedRequest(contents=prompt, config=config, metadata={"index": str(i)})
                for i, prompt in enumerate(prompts)]
    job = gemini_client().batches.create(model=model, src=requests,
                                         config=types.CreateBatchJobConfig(display_name=display_name))
    return job.name


def get_gemini_batch(name: str):
    return gemini_client().batches.get(name=name)


PRICES = {
    "gemini-3.8-flash": (0.75, 3.75),
    "gemini-3.6-flash": (0.75, 3.75),
    "claude-haiku-5-5": (0.10, 0.50),
    "claude-sonnet-5-5": (2.00, 10.00),
}


def estimated_cost(model: str, input_tokens: int, output_tokens: int, batch: bool = False) -> float | None:
    if model not in PRICES:
        return None
    price_in, price_out = PRICES[model]
    factor = 0.5 if batch else 1.0
    return (input_tokens * price_in + output_tokens * price_out) / 1_000_000 * factor


_GEMINI_CLIENT = None


def gemini_client():
    global _GEMINI_CLIENT
    if _GEMINI_CLIENT is None:
        from google import genai
        from google.genai import types

        _GEMINI_CLIENT = genai.Client(api_key=os.environ["GEMINI_API_KEY"],
                                      http_options=types.HttpOptions(timeout=REQUEST_TIMEOUT_SECONDS * 1000))
    return _GEMINI_CLIENT


def gemini_config(schema, model, temperature, max_tokens, effort):
    from google.genai import types

    thinking = None
    if effort and "lite" not in model:
        thinking = types.ThinkingConfig(thinking_level=effort.upper())
    return types.GenerateContentConfig(
        response_mime_type="application/json",
        response_schema=schema,
        temperature=temperature,
        max_output_tokens=max_tokens,
        thinking_config=thinking,
    )


def output_tokens(meta) -> int:
    return (meta.candidates_token_count or 0) + (getattr(meta, "thoughts_token_count", 0) or 0)


def _gemini(prompt, schema, model, temperature, max_tokens, effort):
    response = gemini_client().models.generate_content(
        model=model,
        contents=prompt,
        config=gemini_config(schema, model, temperature, max_tokens, effort),
    )
    meta = response.usage_metadata
    if meta:
        _record(model, meta.prompt_token_count or 0, output_tokens(meta))
    return schema.model_validate_json(response.text)


def _claude(prompt, schema, model, max_tokens, effort):
    import anthropic

    client = anthropic.Anthropic(api_key=os.environ["ANTHROPIC_API_KEY"])
    extra = {"output_config": {"effort": effort}} if effort else {}
    try:
        response = client.messages.parse(
            model=model,
            max_tokens=max_tokens,
            messages=[{"role": "user", "content": prompt}],
            output_format=schema,
            timeout=REQUEST_TIMEOUT_SECONDS,
            **extra,
        )
    except ValidationError as error:
        raise RuntimeError("Claude returned incomplete JSON (output cut off), use a smaller batch "
                           "or raise --max-tokens") from error
    if response.stop_reason == "max_tokens":
        raise RuntimeError("Response was cut off (max_tokens), raise --max-tokens")
    _record(model, response.usage.input_tokens, response.usage.output_tokens)
    return response.parsed_output
