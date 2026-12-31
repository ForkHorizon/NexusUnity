// Simulated input must not claim success: it is only queued, and nobody checks what the game does with it.
using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace UnityMCP.Editor.Tests
{
    public class SimulatedInputTests
    {
        [Test]
        public void Answer_IsSubmittedAndNamesLegacyInput()
        {
            var answer = MCPServerMethods.QueuedInputAnswer();

            Assert.AreEqual("Submitted", (string)answer["status"]);
            string note = (string)answer["note"];
            StringAssert.Contains("UnityEngine.Input", note);
            StringAssert.Contains("StandaloneInputModule", note);
            StringAssert.Contains("did not check", note);
        }

        [Test]
        public void UnknownAction_IsFailedAndNamesTheValidOnes()
        {
            var answer = MCPServerMethods.UnknownInputActionAnswer("tap", "press, move, release");

            Assert.AreEqual("Failed", (string)answer["status"]);
            Assert.AreEqual(
                "Nothing was queued: unknown action 'tap'. Valid actions: press, move, release.",
                (string)answer["note"]);
        }

        // Reads the source: a real call moves the focus and leaves a touch device behind in the Editor.
        [Test]
        public void InputMethods_NeverAnswerSuccess()
        {
            string source = File.ReadAllText(Path.Combine(TestPaths.PackageRoot, "Editor", "MCPServerMethods.Input.cs"));

            StringAssert.DoesNotContain("\"Success\"", source);
            Assert.GreaterOrEqual(Regex.Matches(source, Regex.Escape("= QueuedInputAnswer()")).Count, 2);

            string[] afterDefault = source.Split(new[] { "default:" }, StringSplitOptions.None);
            Assert.AreEqual(3, afterDefault.Length, "each of the two action switches needs a default case");
            for (int i = 1; i < afterDefault.Length; i++)
            {
                string body = afterDefault[i].Split(new[] { "break;" }, StringSplitOptions.None)[0];
                StringAssert.Contains("UnknownInputActionAnswer(", body);
            }
        }
    }
}
