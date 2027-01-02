from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import Mock, call, patch

from nexus_bridge import routing


class RouteToolDispatchTests(unittest.TestCase):
    def test_route_tool_uses_registered_handler(self) -> None:
        handler = Mock(return_value={"result": {"handled": True}})

        with (
            patch.dict(routing._HANDLERS, {"synthetic": handler}, clear=True),
            patch("nexus_bridge._transport.call_unity") as mock_call_unity,
        ):
            response: dict[str, Any] = routing.route_tool("synthetic", {"value": 7})

        self.assertEqual({"result": {"handled": True}}, response)
        handler.assert_called_once_with({"value": 7})
        mock_call_unity.assert_not_called()

    def test_route_tool_falls_back_to_call_unity_for_unknown_route(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            response: dict[str, Any] = routing.route_tool("invoke_method", {"instance_id": 42})

        self.assertEqual({"result": {"ok": True}}, response)
        mock_call_unity.assert_called_once_with("invoke_method", {"instance_id": 42})

    def test_route_tool_dispatches_to_expected_unity_methods(self) -> None:
        test_cases: list[tuple[str, dict[str, Any], str, tuple[Any, ...]]] = [
            (
                "scene_manager",
                {"action": "open", "path": "Assets/TestScene.unity"},
                "open_scene",
                ({"path": "Assets/TestScene.unity"},),
            ),
            (
                "hierarchy_manager",
                {"action": "destroy", "instance_id": 42},
                "destroy_game_object",
                ({"instance_id": 42},),
            ),
            (
                "hierarchy_manager",
                {"action": "set_sibling_index", "instance_id": 42, "index": 2},
                "set_sibling_index",
                ({"instance_id": 42, "index": 2},),
            ),
            (
                "component_manager",
                {"action": "add", "instance_id": 42, "component_name": "BoxCollider"},
                "add_component",
                ({"instance_id": 42, "component_name": "BoxCollider"},),
            ),
            (
                "component_manager",
                {"action": "set_property", "instance_id": 42, "property_name": "m_Mass", "value": 2.5},
                "set_property",
                ({"instance_id": 42, "property_name": "m_Mass", "value": 2.5},),
            ),
            (
                "asset_manager",
                {"action": "create_prefab", "instance_id": 42, "path": "Assets/P.prefab"},
                "create_prefab",
                ({"instance_id": 42, "path": "Assets/P.prefab"},),
            ),
            (
                "search_manager",
                {"strategy": "path", "query": "/Canvas/Button"},
                "find_by_path",
                ({"path": "/Canvas/Button"},),
            ),
            ("asset_manager", {"action": "refresh"}, "refresh_asset_database", ()),
            ("editor_controller", {"action": "get_state"}, "get_editor_state", ()),
            ("ui_automation", {"action": "list_windows"}, "ui_list_windows", ()),
            ("playerprefs_manager", {"action": "list"}, "list_player_prefs", ()),
        ]

        for route_name, route_args, unity_method, unity_params in test_cases:
            with self.subTest(route_name=route_name):
                with patch(
                    "nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}
                ) as mock_call_unity:
                    response: dict[str, Any] = routing.route_tool(route_name, route_args)

                self.assertEqual({"result": {"ok": True}}, response)
                mock_call_unity.assert_called_once_with(unity_method, *unity_params)

    def test_apply_created_transform_accepts_zero_instance_id(self) -> None:
        response: dict[str, Any] = {"result": {"data": {"instance_id": 0}}}
        args: dict[str, Any] = {"position": {"x": 1, "y": 2, "z": 3}}

        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            returned = routing._apply_created_transform(response, args)

        self.assertIs(returned, response)
        mock_call_unity.assert_called_once_with(
            "set_transform",
            {"instance_id": 0, "position": {"x": 1, "y": 2, "z": 3}},
        )


class RouteHandlerTests(unittest.TestCase):
    def test_scene_manager_create_alias_routes_to_create_scene(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            response: dict[str, Any] = routing._route_scene_manager(
                {"action": "create_scene", "name": "Arena", "open_if_exists": True}
            )

        self.assertEqual({"result": {"ok": True}}, response)
        mock_call_unity.assert_called_once_with(
            "create_scene",
            {"name": "Arena", "open_if_exists": True},
        )

    def test_scene_manager_invalid_action_returns_error(self) -> None:
        response: dict[str, Any] = routing._route_scene_manager({"action": "delete"})

        self.assertEqual(-32602, response["error"]["code"])
        self.assertIn("Invalid action: delete", response["error"]["message"])

    def test_editor_controller_run_tests_wait_delegates_to_helper(self) -> None:
        expected_response: dict[str, Any] = {"result": {"status": "Success"}}

        with patch("nexus_bridge.routes_editor._run_tests_wait", return_value=expected_response) as mock_run_tests_wait:
            response: dict[str, Any] = routing._route_editor_controller(
                {"action": "run_tests_wait", "timeout_seconds": 9}
            )

        self.assertEqual(expected_response, response)
        mock_run_tests_wait.assert_called_once_with({"action": "run_tests_wait", "timeout_seconds": 9})

    def test_playerprefs_delete_forwards_confirm(self) -> None:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            response: dict[str, Any] = routing._route_playerprefs_manager(
                {"action": "delete", "key": "all", "confirm": True}
            )

        self.assertEqual({"result": {"ok": True}}, response)
        mock_call_unity.assert_called_once_with("delete_player_pref", {"key": "all", "confirm": True})

    def test_hierarchy_manager_create_applies_transform_after_create(self) -> None:
        create_response: dict[str, Any] = {"result": {"data": {"instance_id": 12}}}
        transform_response: dict[str, Any] = {"result": {"ok": True}}

        with patch(
            "nexus_bridge._transport.call_unity", side_effect=[create_response, transform_response]
        ) as mock_call_unity:
            response: dict[str, Any] = routing._route_hierarchy_manager(
                {"action": "create", "name": "Cube", "position": {"x": 1, "y": 2, "z": 3}}
            )

        self.assertEqual(create_response, response)
        self.assertEqual(
            [
                call("create_game_object", {"name": "Cube"}),
                call("set_transform", {"instance_id": 12, "position": {"x": 1, "y": 2, "z": 3}}),
            ],
            mock_call_unity.call_args_list,
        )

    def test_asset_read_and_update_route_to_scriptable_object_methods(self) -> None:
        path = "Assets/Levels.asset"
        properties = {"levels.Array.data[1].stones": 7, "price": None}
        answer: dict[str, Any] = {"result": {"status": "Partial", "errors": [{"field": "price", "error": "no"}]}}

        for args, method in (
            ({"path": path}, "read_scriptable_object"),
            ({"path": path, "properties": properties}, "update_scriptable_object"),
        ):
            with (
                self.subTest(method=method),
                patch("nexus_bridge._transport.call_unity", return_value=answer) as mock_call_unity,
            ):
                action = method.split("_")[0]
                self.assertEqual(answer, routing.route_tool("asset_manager", {"action": action, **args}))
                mock_call_unity.assert_called_once_with(method, args)

    def test_asset_read_keeps_a_field_named_content_out_of_the_top_level(self) -> None:
        error: dict[str, Any] = {"error": {"code": -32000, "message": "ScriptableObject not found"}}
        fields = {"status": "Success", "content": "Hello"}
        cases: list[tuple[dict[str, Any], dict[str, Any]]] = [
            (
                {"result": {**fields, "fields_with_reserved_names": {"type": "Sword"}}},
                {
                    "result": {
                        "status": "Success",
                        "fields_with_reserved_names": {"type": "Sword", "content": "Hello"},
                    }
                },
            ),
            ({"result": fields}, {"result": {"status": "Success", "fields_with_reserved_names": {"content": "Hello"}}}),
            (error, error),
        ]
        for answer, expected in cases:
            with self.subTest(answer=answer), patch("nexus_bridge._transport.call_unity", return_value=answer):
                response = routing.route_tool("asset_manager", {"action": "read", "path": "Assets/A.asset"})
                self.assertEqual(expected, response)

    def _create_with_failed_transform(self, error: dict[str, Any]) -> tuple[dict[str, Any], int]:
        """The answer when the object exists and the second call fails, and how many calls were sent."""
        answers = [{"result": {"data": {"instance_id": 12}}}, {"error": error}]
        with patch("nexus_bridge._transport.call_unity", side_effect=answers) as mock_call_unity:
            args = {"action": "create", "name": "Cube", "position": {"x": 1}}
            return routing.route_tool("hierarchy_manager", args), mock_call_unity.call_count

    def test_create_says_the_object_exists_when_its_transform_times_out(self) -> None:
        message = (
            "The object was created (instance_id 12), but Unity was too busy to set its position, rotation or scale. "
            'Do not create it again. Wait with unity_wait(condition="editor_idle"), then call '
            'unity_hierarchy_manager(action="set_transform", instance_id=12) with the same values.'
        )
        data = {"code": "timeout", "outcome": "partial", "retryable": False, "instance_id": 12}
        expected = {"error": {"code": -32000, "message": message, "data": data}}
        for outcome, retryable in (("not_applied", True), ("unknown", False)):
            with self.subTest(outcome=outcome):
                fields = {"code": "timeout", "outcome": outcome, "retryable": retryable}
                response = self._create_with_failed_transform({"code": -32000, "message": "busy", "data": fields})

                self.assertEqual((expected, 2), response)

    def test_create_passes_other_transform_errors_on(self) -> None:
        error = {"code": -32000, "message": "Object not found"}

        self.assertEqual(({"error": error}, 2), self._create_with_failed_transform(error))

    def test_write_and_compile_writes_nothing_when_the_old_logs_stay(self) -> None:
        data = {"code": "timeout", "outcome": "not_applied", "retryable": True}
        busy = {"error": {"code": -32000, "message": "Unity was busy", "data": data}}
        old_error = {"result": {"logs": [{"Type": "Error", "Message": "error CS0103 of an earlier compile"}]}}
        ready = {"result": {"status": "Ready", "time_waited_seconds": 1.0}}

        with (
            patch(
                "nexus_bridge._transport.call_unity", side_effect=[busy, {"result": "ok"}, old_error]
            ) as mock_call_unity,
            patch("nexus_bridge.routes_editor._wait_for_compilation", return_value=ready),
        ):
            response = routing.route_tool("write_and_compile", {"files": [{"path": "Assets/A.cs", "content": "a"}]})

        self.assertEqual(busy, response)
        mock_call_unity.assert_called_once_with("clear_logs")


class ActionTypeTests(unittest.TestCase):
    def test_action_that_is_not_text_is_an_invalid_action(self) -> None:
        for tool in ("hierarchy_manager", "scene_manager"):
            with self.subTest(tool=tool):
                error = routing.route_tool(tool, {"action": ["a"]})["error"]

                self.assertEqual(-32602, error["code"])
                self.assertTrue(error["message"].startswith("Invalid action"))


class SetPropertyRouteTests(unittest.TestCase):
    def _route(self, **args: Any) -> tuple[dict[str, Any], Mock]:
        with patch("nexus_bridge._transport.call_unity", return_value={"result": {"ok": True}}) as mock_call_unity:
            response = routing.route_tool("component_manager", {"action": "set_property", "instance_id": 42, **args})
        return response, mock_call_unity

    def test_set_property_with_component_name_routes_to_update_component(self) -> None:
        for value in (3, "#FF0000", {"r": 1}, [1, 2], None, False):
            with self.subTest(value=value):
                response, mock_call_unity = self._route(
                    component_name="Light", property_name="m_Intensity", value=value
                )
                self.assertEqual({"result": {"ok": True}}, response)
                mock_call_unity.assert_called_once_with(
                    "update_component",
                    {"instance_id": 42, "component_name": "Light", "properties": {"m_Intensity": value}},
                )

    def test_set_property_without_component_name_sends_three_arguments(self) -> None:
        expected = {"instance_id": 42, "property_name": "m_Layer", "value": 5}
        for extra in ({}, {"component_name": None}, {"component_name": ""}):
            with self.subTest(extra=extra):
                _, mock_call_unity = self._route(property_name="m_Layer", value=5, **extra)
                mock_call_unity.assert_called_once_with("set_property", expected)

    def test_set_property_without_a_value_sends_nothing(self) -> None:
        message = "set_property needs value. Send null to clear a reference. Nothing was changed."
        for extra in ({}, {"component_name": "Light"}):
            with self.subTest(extra=extra):
                response, mock_call_unity = self._route(property_name="m_Layer", **extra)
                self.assertEqual({"error": {"code": -32602, "message": message}}, response)
                mock_call_unity.assert_not_called()

        for value in (None, False, 0, ""):
            with self.subTest(value=value):
                _, mock_call_unity = self._route(property_name="m_Layer", value=value)
                mock_call_unity.assert_called_once_with(
                    "set_property", {"instance_id": 42, "property_name": "m_Layer", "value": value}
                )

    def test_set_property_without_a_property_name_sends_nothing(self) -> None:
        message = "set_property needs property_name. Nothing was changed."
        for name in ({}, {"property_name": None}, {"property_name": ""}, {"property_name": ["m_Layer"]}):
            for extra in ({}, {"component_name": "Light"}):
                with self.subTest(name=name, extra=extra):
                    response, mock_call_unity = self._route(value=5, **name, **extra)
                    self.assertEqual({"error": {"code": -32602, "message": message}}, response)
                    mock_call_unity.assert_not_called()


class DuplicateRoutingTests(unittest.TestCase):
    def _route(self, answer: dict[str, Any], **args: Any) -> tuple[dict[str, Any], Mock]:
        with patch("nexus_bridge._transport.call_unity", return_value=answer) as mock_call_unity:
            response = routing.route_tool("hierarchy_manager", {"action": "duplicate", "instance_id": 42, **args})
        return response, mock_call_unity

    def test_duplicate_forwards_names(self) -> None:
        copies = [{"name": "Row 2", "instance_id": -1200}, {"name": "Row 3", "instance_id": -1260}]
        answer = {"result": {"status": "Success", **copies[0], "objects": copies}}
        response, mock_call_unity = self._route(answer, names=["Row 2", "Row 3"])
        self.assertEqual(answer, response)
        mock_call_unity.assert_called_once_with("duplicate_object", {"instance_id": 42, "names": ["Row 2", "Row 3"]})

        refusal = {"error": {"code": -32000, "message": "names needs at least one non-empty name."}}
        response, mock_call_unity = self._route(refusal, names=[])
        self.assertEqual(refusal, response)
        mock_call_unity.assert_called_once_with("duplicate_object", {"instance_id": 42, "names": []})

    def test_duplicate_names_with_an_old_package_is_an_error(self) -> None:
        old_answer = {"result": {"name": "Row 1", "instance_id": -1200}}
        response, _ = self._route(old_answer, names=["Row 2", "Row 3"])
        message = (
            "This Unity package does not know 'names'. It made ONE copy, 'Row 1' (instance_id -1200), and no other. "
            "Rename or destroy it, and update the package."
        )
        self.assertEqual({"error": {"code": -32000, "message": message}}, response)

        self.assertEqual(old_answer, self._route(old_answer)[0])
        for answer in ({"result": {}}, {"error": {"code": -32000, "message": "Object not found"}}):
            with self.subTest(answer=answer):
                self.assertEqual(answer, self._route(answer, names=["Row 2"])[0])

    def test_duplicate_omits_absent_names(self) -> None:
        for extra in ({}, {"names": None}):
            with self.subTest(extra=extra):
                _, mock_call_unity = self._route({"result": {"name": "Row 1", "instance_id": -1200}}, **extra)
                mock_call_unity.assert_called_once_with("duplicate_object", {"instance_id": 42})


if __name__ == "__main__":
    unittest.main()
