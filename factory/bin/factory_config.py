"""The factory's config: factory/config.json merged with factory/config.local.json.

config.json is shipped and overwritten on update; config.local.json belongs to
the project and holds only the keys it changes. Objects merge key by key; any
other local value (list, scalar, null) replaces the shipped one whole.
"""

import json
import sys
from pathlib import Path


def merge(base, local):
    """A new dict: `local` over `base`, merging nested dicts. Neither input is changed."""
    out = dict(base)
    for key, value in local.items():
        if isinstance(value, dict) and isinstance(out.get(key), dict):
            out[key] = merge(out[key], value)
        else:
            out[key] = value
    return out


def _read(path):
    try:
        return json.loads(path.read_text())
    except json.JSONDecodeError as e:
        _fail(f"factory/{path.name} is not valid JSON: {e}")


def _fail(msg):
    print(f"{Path(sys.argv[0]).name}: {msg}", file=sys.stderr)
    sys.exit(1)


def load(factory_dir):
    """config.json, merged with config.local.json if it exists."""
    factory_dir = Path(factory_dir)
    config = _read(factory_dir / "config.json")
    local_path = factory_dir / "config.local.json"
    if not local_path.exists():
        return config
    local = _read(local_path)
    if not isinstance(local, dict):
        _fail(f"factory/{local_path.name} must be a JSON object, not {type(local).__name__}")
    return merge(config, local)
