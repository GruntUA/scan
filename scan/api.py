"""Whitelisted-методи діалогу сканування (`/api/v1/method/scan.api.*`)."""

from typing import Any

from grunt.api.context import whitelist

from scan import settings


@whitelist(method="GET")
async def client_settings() -> dict[str, Any]:
    """Що потрібно діалогу: порт агента, інсталятор, мінімальна версія, типові параметри."""
    return (await settings.get_settings()).as_dict()
