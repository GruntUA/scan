"""Controller for ScanSettings.

Lifecycle hooks — override any method to add custom logic:
  before_insert  — before a NEW document is saved to DB
  after_insert   — after a NEW document is saved to DB
  validate       — runs before every save (insert or update), raise to block
  before_save    — before an EXISTING document is updated
  after_save     — after an EXISTING document is updated
  before_delete  — before document is deleted
  after_delete   — after document is deleted

Access fields:
  self.field_name          — read field value
  self.field_name = value  — set field value
  self.data                — full document dict
  self.doctype             — DocType name ("ScanSettings")
  grunt.session_user()     — the session user's email
  self.session             — async SQLAlchemy session (for advanced queries)
"""

from grunt.document.base import Document


class ScanSettings(Document):
    # begin: auto-generated types
    # This code is auto-generated. Do not modify anything in this block.

    agent_port: int | None = None  # Порт агента
    installer_url: str | None = None  # Посилання на інсталятор агента
    min_agent_version: str | None = None  # Мінімальна версія агента
    default_dpi: str | None = None  # Роздільність за замовчуванням
    default_color: str | None = None  # Колір за замовчуванням

    # end: auto-generated types

    async def validate(self) -> None:
        """Runs before every save — raise an exception to block."""
        pass

    async def before_save(self) -> None:
        """Runs before an existing document is updated."""
        pass

    async def after_save(self) -> None:
        """Runs after document is saved to the database."""
        pass
