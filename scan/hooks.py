"""Event hooks for Сканування.

Register handlers with @on("<event>").

Supported events:
  before_save     — before a document is saved (new or existing)
  after_save      — after a document is saved
  before_delete   — before a document is deleted
  after_delete    — after a document is deleted
  on_transition   — after a workflow state transition
  on_submit       — after a document is submitted
"""

# from typing import Any
#
# from grunt.hooks import on, on_doc
#
#
# @on("before_save")
# async def my_before_save_hook(doctype: str, doc: Any, user: Any, **kwargs: Any) -> None:
#     if doctype != "MyDocType":
#         return
#     # your logic here
#
#
# @on_doc("MyDocType", "after_save")  # the same, for one DocType
# async def my_doc_hook(doc: Any, user: Any, **kwargs: Any) -> None:
#     ...
