"""Tests for the texts of the unity_search_manager tool schema."""

from __future__ import annotations

import unittest

from nexus_bridge.schemas import MCP_TOOLS


class SearchManagerSchemaTests(unittest.TestCase):
    def test_search_schema_explains_query_type_and_path(self) -> None:
        tool = next(tool for tool in MCP_TOOLS if tool["name"] == "unity_search_manager")
        description = tool["inputSchema"]["properties"]["strategy"]["description"]

        for text in (
            "query is a case-insensitive regex",
            "component type name",
            "At most 50 rows",
            "active or not",
        ):
            self.assertIn(text, description)


if __name__ == "__main__":
    unittest.main()
