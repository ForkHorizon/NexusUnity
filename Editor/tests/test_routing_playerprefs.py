"""Routing tests for unity_playerprefs_manager: many keys in one call, and no lost values."""

from __future__ import annotations

import unittest
from typing import Any
from unittest.mock import Mock, call, patch

from nexus_bridge import routing
from nexus_bridge.schemas_diagnostics import PLAYERPREFS_MANAGER_TOOL

VALUES_FORM = 'values must be an object with 1 to 50 entries, for example {"Level": 5}. Nothing was written.'
KEYS_FORM = "keys must be a list with 1 to 50 key names. Nothing was deleted."
KEYS_ALL = (
    "'all' is not allowed in keys, because it stands for every saved value. Nothing was deleted. "
    'To clear everything use key "all" with confirm true.'
)
VALUE_MISSING = "value is required. Nothing was written. To remove a saved value use action delete."
SET_KEY_MISSING = "key is required (or values for several keys). Nothing was written."
UNKNOWN_OUTCOME = (
    "Unexpected answer from batch_execute. The outcome is UNKNOWN: read the keys back before you send this again."
)


def _null(key: str) -> str:
    return f"values: '{key}' is null. To remove a saved value use action delete. Nothing was written."


def _not_storable(key: str) -> str:
    return (
        f"values: '{key}' cannot be stored. Allowed: a whole number (32 bit), a decimal number, a text. "
        "Nothing was written."
    )


def _route(args: dict[str, Any], answer: Any = None) -> tuple[Any, Mock]:
    with patch("nexus_bridge._transport.call_unity", return_value=answer) as unity:
        return routing.route_tool("playerprefs_manager", args), unity


def _batch(*results: Any) -> dict[str, Any]:
    return {"result": {"results": list(results)}}


def _set_request(key: str, value: Any, kind: str) -> dict[str, Any]:
    return {"method": "set_player_pref", "params": {"key": key, "value": value, "type": kind}}


def _delete_request(key: str) -> dict[str, Any]:
    return {"method": "delete_player_pref", "params": {"key": key}}


class PlayerPrefsRoutingTests(unittest.TestCase):
    def _assert_refused(self, args: dict[str, Any], message: str) -> None:
        with self.subTest(args=args):
            response, unity = _route(args)
            self.assertEqual({"error": {"code": -32602, "message": message}}, response)
            unity.assert_not_called()

    def test_playerprefs_values_become_one_batch_call(self) -> None:
        args = {"action": "set", "values": {"Level": 5, "Volume": 0.5, "Name": "Ann"}}
        requests = [
            _set_request("Level", 5, "int"),
            _set_request("Volume", 0.5, "float"),
            _set_request("Name", "Ann", "string"),
        ]
        written = {"Level": "int", "Volume": "float", "Name": "string"}
        for extra in ({}, {"key": None, "value": None, "type": None}):
            with self.subTest(extra=extra):
                response, unity = _route({**args, **extra}, _batch("Success", "Success", "Success"))
                self.assertEqual({"result": {"status": "Success", "written": written}}, response)
                self.assertEqual([call("batch_execute", {"requests": requests})], unity.call_args_list)

    def test_playerprefs_type_float_takes_whole_numbers(self) -> None:
        response, unity = _route({"action": "set", "values": {"Volume": 1}, "type": "float"}, _batch("Success"))
        self.assertEqual({"result": {"status": "Success", "written": {"Volume": "float"}}}, response)
        unity.assert_called_once_with("batch_execute", {"requests": [_set_request("Volume", 1, "float")]})

        for value, kind in (("5", "int"), (1.0, "int"), (5, "string"), (0.5, "string"), ("1", "float")):
            message = f"values: 'a' is not of the type {kind}. Nothing was written."
            self._assert_refused({"action": "set", "values": {"a": value}, "type": kind}, message)
        for kind in ("bool", "", ["int"]):
            message = "type must be string, int or float. Nothing was written."
            self._assert_refused({"action": "set", "values": {"a": 1}, "type": kind}, message)

    def test_playerprefs_missing_or_null_value_is_an_error_and_calls_nothing(self) -> None:
        key_messages = {
            "get": "key is required. Nothing was read.",
            "set": SET_KEY_MISSING,
            "delete": "key is required (or keys for several keys). Nothing was deleted.",
        }
        for action, message in key_messages.items():
            for key in ({}, {"key": None}, {"key": ""}):
                self._assert_refused({"action": action, "value": "x", **key}, message)
        self._assert_refused({"action": "set"}, SET_KEY_MISSING)
        self._assert_refused({"action": "get", "keys": ["a"]}, key_messages["get"])
        self._assert_refused({"action": "set", "key": "a"}, VALUE_MISSING)
        self._assert_refused({"action": "set", "key": "a", "value": None}, VALUE_MISSING)
        self._assert_refused({"action": "set", "values": {"a": None}}, _null("a"))

    def test_playerprefs_empty_text_is_a_valid_value(self) -> None:
        response, unity = _route({"action": "set", "key": "a", "value": ""}, {"result": "Success"})
        self.assertEqual({"result": "Success"}, response)
        unity.assert_called_once_with("set_player_pref", {"key": "a", "value": "", "type": "string"})

    def test_playerprefs_bad_values_are_refused_before_anything_is_sent(self) -> None:
        for values in ({}, [1], "x", {f"k{index}": index for index in range(51)}):
            self._assert_refused({"action": "set", "values": values}, VALUES_FORM)
        for value in (True, [1], {"b": 1}, 2**31, -(2**31) - 1, float("inf"), float("nan"), 1e39):
            self._assert_refused({"action": "set", "values": {"a": value}}, _not_storable("a"))
        self._assert_refused({"action": "set", "values": {"a": 2**31}, "type": "float"}, _not_storable("a"))
        empty_key = "values: an empty key is not allowed. Nothing was written."
        self._assert_refused({"action": "set", "values": {"": 1}}, empty_key)
        self._assert_refused({"action": "set", "values": {"good": 1, "bad": None}}, _null("bad"))
        self._assert_refused({"action": "set", "values": {"first": True, "second": None}}, _not_storable("first"))

    def test_playerprefs_limits_are_included(self) -> None:
        values: dict[str, Any] = {f"k{index}": index for index in range(48)}
        values.update({"low": -(2**31), "high": 2**31 - 1})
        response, _ = _route({"action": "set", "values": values}, _batch(*["Success"] * 50))
        self.assertEqual({"status": "Success", "written": dict.fromkeys(values, "int")}, response["result"])

        keys = [f"k{index}" for index in range(50)]
        response, _ = _route({"action": "delete", "keys": keys}, _batch(*["Success"] * 50))
        self.assertEqual({"status": "Success", "deleted": keys}, response["result"])

    def test_playerprefs_keys_become_one_batch_call(self) -> None:
        args = {"action": "delete", "keys": ["a", "b", "a"], "confirm": True}
        response, unity = _route(args, _batch("Success", "Success"))
        self.assertEqual({"result": {"status": "Success", "deleted": ["a", "b"]}}, response)
        requests = [_delete_request("a"), _delete_request("b")]
        self.assertEqual([call("batch_execute", {"requests": requests})], unity.call_args_list)

    def test_playerprefs_keys_all_is_rejected(self) -> None:
        for extra in ({}, {"confirm": True}):
            self._assert_refused({"action": "delete", "keys": ["a", "all"], **extra}, KEYS_ALL)

    def test_playerprefs_bad_keys_are_refused_before_anything_is_sent(self) -> None:
        bad_keys = ([], "a", ["a", ""], ["a", 1], ["a", None], ["all", ""], ["a"] * 51)
        for keys in bad_keys:
            self._assert_refused({"action": "delete", "keys": keys}, KEYS_FORM)

    def test_playerprefs_both_forms_together_are_refused(self) -> None:
        both_set = "Pass key and value, or values, not both. Nothing was written."
        for extra in ({"key": "a"}, {"key": ""}, {"value": "x"}):
            self._assert_refused({"action": "set", "values": {"b": 1}, **extra}, both_set)
        both_delete = "Pass key or keys, not both. Nothing was deleted."
        for key in ("a", ""):
            self._assert_refused({"action": "delete", "keys": ["b"], "key": key}, both_delete)

    def test_playerprefs_failed_keys_are_named(self) -> None:
        bad = {"status": "Error", "message": "disk full"}
        failed = [{"key": key, "message": "disk full"} for key in ("a", "b", "c")]
        set_args = {"action": "set", "values": {"a": 1, "b": 2, "c": 3}}
        delete_args = {"action": "delete", "keys": ["a", "b", "c"]}
        cases: list[tuple[dict[str, Any], str, Any, Any]] = [
            (set_args, "written", {"a": "int", "c": "int"}, {}),
            (delete_args, "deleted", ["a", "c"], []),
        ]
        for args, word, some, none in cases:
            with self.subTest(action=args["action"]):
                ending = f"keys failed. The keys under '{word}' are done and stay so."
                response, _ = _route(args, _batch("Success", bad, "Success"))
                partial = {"status": "Partial", word: some, "failed": [failed[1]], "message": f"1 of 3 {ending}"}
                self.assertEqual({"result": partial}, response)

                response, _ = _route(args, _batch(bad, bad, bad))
                nothing = {"status": "Failed", word: none, "failed": failed, "message": f"3 of 3 {ending}"}
                self.assertEqual({"result": nothing}, response)

    def test_playerprefs_batch_error_and_strange_answer(self) -> None:
        unknown = {"error": {"code": -32000, "message": UNKNOWN_OUTCOME}}
        error = {"error": {"code": -32000, "message": "Unity Server unreachable"}}
        strange = ({"result": {}}, {"result": "Success"}, None, _batch("Success"), _batch("Success", None))
        for args in ({"action": "set", "values": {"a": 1, "b": 2}}, {"action": "delete", "keys": ["a", "b"]}):
            self.assertEqual(error, _route(args, error)[0])
            for answer in strange:
                with self.subTest(action=args["action"], answer=answer):
                    self.assertEqual(unknown, _route(args, answer)[0])

    def test_playerprefs_single_key_variants_stay_strict(self) -> None:
        variants = PLAYERPREFS_MANAGER_TOOL["inputSchema"]["oneOf"]
        for action, required in (("set", ["action", "key", "value"]), ("delete", ["action", "key"])):
            first = next(row for row in variants if row["properties"]["action"]["const"] == action)
            self.assertCountEqual(required, first["required"])
