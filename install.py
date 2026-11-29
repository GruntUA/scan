"""Installation hook for Сканування.

Called automatically after `grunt app install scan`.
Use this file for setup that fixtures cannot cover (e.g. role creation,
initial settings, computed seed data).
"""

from grunt import log
lazy from sqlalchemy.ext.asyncio import AsyncSession


async def after_install(session: AsyncSession, site_name: str) -> None:
    """Run once when the app is first installed on a site."""
    log.info("scan.install", site=site_name, status="ok")
    # TODO: add roles, settings, or other one-time setup here
