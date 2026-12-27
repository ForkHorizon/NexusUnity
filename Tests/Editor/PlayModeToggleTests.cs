// Tests the answers of toggle_play_mode and pause_play_mode, and what Unity is told, without a real Play Mode switch.
using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace UnityMCP.Editor.Tests
{
    public class PlayModeToggleTests
    {
        private const string EnteringNote =
            "Play Mode has been requested, not reached. Call unity_wait(condition=\"play_mode\", state=true).";
        private const string ExitingNote =
            "Leaving Play Mode has been requested, not finished. Call unity_wait(condition=\"play_mode\", state=false).";
        private const string CompileErrorText =
            "Play Mode was NOT started: Unity has compile errors. Fix them, call refresh_assets, then play again.";

        // Never call toggle_play_mode here: on macOS it raises a Unity window, also in batch mode.
        private readonly List<bool> _told = new List<bool>();

        [Test]
        public void Result_Entering_SaysRequestedNotReached()
        {
            JObject result = MCPServerMethods.BuildPlayToggleResult(false, false, true);

            AssertAnswer(result, "Entering", true, false, EnteringNote);
        }

        [Test]
        public void Result_Exiting_SaysRequestedNotReached()
        {
            JObject result = MCPServerMethods.BuildPlayToggleResult(true, true, false);

            AssertAnswer(result, "Exiting", false, true, ExitingNote);
        }

        [Test]
        public void Result_AlreadyInState_HasNoTransition()
        {
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(true, true, true), "AlreadyInState", true, true, null);
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(false, false, false), "AlreadyInState", false, false, null);
        }

        [Test]
        public void Result_DuringTransition_IsNeverAlreadyInState()
        {
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(false, true, false), "Exiting", false, false, ExitingNote);
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(true, false, false), "Exiting", false, true, ExitingNote);
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(false, true, true), "Entering", true, false, EnteringNote);
            AssertAnswer(MCPServerMethods.BuildPlayToggleResult(true, false, true), "Entering", true, true, EnteringNote);

            Assert.AreEqual("Exiting", Request(false, false, true, false));
            CollectionAssert.AreEqual(new[] { false }, _told);
        }

        [Test]
        public void Request_AlreadyInState_StillPassesTheWantedState()
        {
            Assert.AreEqual("AlreadyInState", Request(true, true, true, false));
            CollectionAssert.AreEqual(new[] { true }, _told);
            Assert.AreEqual("AlreadyInState", Request(false, false, false, false));
            CollectionAssert.AreEqual(new[] { false }, _told);
        }

        [Test]
        public void NullValue_TogglesInsteadOfThrowing()
        {
            Assert.IsNull(Read("{\"value\": null}"));
            Assert.IsNull(Read("{}"));
            Assert.IsNull(MCPServerMethods.ReadOptionalBool(JValue.CreateNull(), "value"));
            Assert.IsNull(MCPServerMethods.ReadOptionalBool(null, "value"));
            Assert.AreEqual(true, Read("{\"value\": true}"));
            Assert.AreEqual(false, Read("{\"value\": false}"));

            Assert.AreEqual("Entering", Request(null, false, false, false));
            CollectionAssert.AreEqual(new[] { true }, _told);
            Assert.AreEqual("Exiting", Request(null, true, true, false));
            CollectionAssert.AreEqual(new[] { false }, _told);
        }

        [Test]
        public void ReadOptionalBool_BadValue_Throws()
        {
            foreach (string bad in new[] { "{\"value\": \"no\"}", "{\"value\": \"\"}", "{\"value\": {}}", "[]" })
                Assert.That(() => Read(bad), Throws.Exception, bad);

            Assert.AreEqual(true, Read("{\"value\": \"true\"}"));
            Assert.AreEqual(true, Read("{\"value\": 1}"));
            Assert.AreEqual(false, Read("{\"value\": 0}"));
        }

        [Test]
        public void CompileErrors_Refuse()
        {
            AssertRefused(true, false, false);
            AssertRefused(null, false, false);
            AssertRefused(true, false, true);
            AssertRefused(true, true, false);

            Assert.AreEqual("AlreadyInState", Request(false, false, false, true));
            CollectionAssert.AreEqual(new[] { false }, _told);
            Assert.AreEqual("AlreadyInState", Request(true, true, true, true));
            CollectionAssert.AreEqual(new[] { true }, _told);
            Assert.AreEqual("Exiting", Request(false, true, true, true));
            CollectionAssert.AreEqual(new[] { false }, _told);
        }

        [Test]
        public void Pause_NullValue_DoesNotThrow()
        {
            bool before = EditorApplication.isPaused;
            try
            {
                JObject response = Rpc(JValue.CreateNull());

                Assert.IsNull(response["error"], response.ToString());
                Assert.AreEqual(!before, response["result"]["is_paused"].Value<bool>());
            }
            finally
            {
                EditorApplication.isPaused = before;
            }
        }

        [Test]
        public void Pause_True_AnswersTheNewState()
        {
            bool before = EditorApplication.isPaused;
            try
            {
                Assert.AreEqual(true, Rpc(true)["result"]["is_paused"].Value<bool>());
                Assert.AreEqual(false, Rpc(false)["result"]["is_paused"].Value<bool>());
            }
            finally
            {
                EditorApplication.isPaused = before;
            }
        }

        private static bool? Read(string json) => MCPServerMethods.ReadOptionalBool(JToken.Parse(json), "value");

        private static JObject Rpc(JToken value) => JObject.Parse(MCPServerMethods.ProcessJsonRpc(new JObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "pause_play_mode", ["params"] = new JObject { ["value"] = value }
        }.ToString(Formatting.None)));

        private static void AssertAnswer(JObject result, string status, bool requested, bool isPlaying, string note)
        {
            var expected = new JObject
            {
                ["status"] = status, ["requested"] = requested, ["is_playing"] = isPlaying, ["transition"] = note != null
            };
            if (note != null) expected["note"] = note;

            Assert.AreEqual(expected.ToString(), result.ToString());
        }

        /// <summary>Asks for a state, records in <c>_told</c> what Unity is told, and returns the status word.</summary>
        private string Request(bool? value, bool isPlaying, bool willBePlaying, bool compileErrors)
        {
            _told.Clear();
            return MCPServerMethods.RequestPlayState(value, isPlaying, willBePlaying, compileErrors, _told.Add)["status"].ToString();
        }

        private void AssertRefused(bool? value, bool isPlaying, bool willBePlaying)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Request(value, isPlaying, willBePlaying, true));
            Assert.AreEqual(CompileErrorText, error.Message);
            CollectionAssert.IsEmpty(_told);
        }
    }
}
