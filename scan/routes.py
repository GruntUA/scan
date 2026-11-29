"""Custom FastAPI routes for Сканування.

The app loader includes this router under /api/v1/app/scan, so with
the prefix below a route lives at /api/v1/app/scan/scan/...
Use it for endpoints that are not covered by the generic /docs/* CRUD API.
"""

from grunt.api.router import GruntRouter

# GruntRouter puts the grunt context (DB session, user) around every endpoint;
# optional_auth=True lets guests in too (handlers see user=None).
router = GruntRouter(prefix="/scan", tags=["Сканування"])


# @router.get("/ping")
# async def ping() -> dict:
#     return {"status": "ok", "app": "scan"}
