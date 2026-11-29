"""Налаштування сканування (singleton ``ScanSettings``) зі значеннями за замовчуванням.

Поки singleton не збережено жодного разу (або поле порожнє), діють ``default`` з
його JSON — один перелік типових значень і для форми, і для коду.
"""

import json
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

import grunt

DOCTYPE = "ScanSettings"
_SCHEMA = Path(__file__).parent / "doctypes" / DOCTYPE / f"{DOCTYPE}.json"


def defaults() -> dict[str, Any]:
    fields = json.loads(_SCHEMA.read_text(encoding="utf-8"))["fields"]
    return {f["fieldname"]: f["default"] for f in fields if "default" in f}


@dataclass(frozen=True)
class ScanSettings:
    agent_port: int
    installer_url: str
    min_agent_version: str
    default_dpi: int
    default_color: str

    def as_dict(self) -> dict[str, Any]:
        return asdict(self)


def _int(value: Any, fallback: int) -> int:
    try:
        return int(value)
    except TypeError, ValueError:
        return fallback


async def get_settings() -> ScanSettings:
    base = defaults()
    data = dict(base)
    async with grunt.system_context():  # налаштування читає будь-хто зі сесією
        doc = await grunt.find_doc(DOCTYPE, DOCTYPE)
    if doc:
        data.update({k: v for k, v in dict(doc).items() if v not in (None, "")})

    port = _int(data.get("agent_port"), int(base["agent_port"]))
    if not 1 <= port <= 65535:
        port = int(base["agent_port"])
    return ScanSettings(
        agent_port=port,
        installer_url=str(data.get("installer_url") or "").strip(),
        min_agent_version=str(data.get("min_agent_version") or "").strip(),
        default_dpi=_int(data.get("default_dpi"), int(base["default_dpi"])),
        default_color=str(data.get("default_color") or base["default_color"]),
    )
