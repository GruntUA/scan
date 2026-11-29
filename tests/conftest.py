"""Test fixtures for scan - built on grunt's shared app-test harness."""

from pathlib import Path

from grunt.testkit import make_app_fixtures

globals().update(make_app_fixtures(Path(__file__).parent.parent, "scan"))
