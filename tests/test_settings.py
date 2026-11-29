"""Налаштування сканування: типові значення з JSON, збережені — поверх них."""

import grunt
import pytest
from scan import api, settings


@pytest.fixture
async def saved(ctx, db_session):
    async def save(values: dict) -> None:
        if await grunt.find_doc("ScanSettings", "ScanSettings"):
            await grunt.save_doc("ScanSettings", "ScanSettings", values)
        else:
            await grunt.new_doc("ScanSettings", {"name": "ScanSettings", **values})
        await db_session.commit()

    yield save
    await grunt.delete_doc("ScanSettings", "ScanSettings")
    await db_session.commit()


async def test_defaults_until_saved(ctx):
    result = await api.client_settings()
    assert result == {
        "agent_port": 47380,
        "installer_url": "",
        "min_agent_version": "",
        "default_dpi": 200,
        "default_color": "Сірий",
    }


async def test_saved_values_override_defaults(saved):
    await saved(
        {"agent_port": 50000, "installer_url": " https://x/agent.msi ", "default_dpi": "300"}
    )
    result = await api.client_settings()
    assert result["agent_port"] == 50000
    assert result["installer_url"] == "https://x/agent.msi"
    assert result["default_dpi"] == 300
    assert result["default_color"] == "Сірий"


async def test_bad_port_falls_back(saved):
    await saved({"agent_port": 70000})
    assert (await settings.get_settings()).agent_port == 47380
