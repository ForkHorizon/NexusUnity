// Contract tests of the raw method invoke_method: what callers rely on today.
using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    /// <summary>
    /// Pins the contract of invoke_method, called through ProcessJsonRpc like a client does.
    /// Only what callers rely on is checked: an answer may get more fields and an error may get more text.
    /// </summary>
    // Not pinned on purpose: a component id as instance_id. It is an error today (#194); T072 makes it work and adds the test.
    public partial class InvokeMethodContractTests
    {
        // With the namespace: from the second test run in one Editor on, Unity no longer finds the component by its short name.
        private const string FixtureName = "UnityMCP.Editor.Tests." + nameof(InvokeMethodFixture);

        private GameObject _target;
        private InvokeMethodFixture _fixture;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _target = new GameObject("InvokeMethodTarget");
            _fixture = _target.AddComponent<InvokeMethodFixture>();
            Assert.IsTrue(_fixture != null, "Unity did not add InvokeMethodFixture to the object");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_target);
        }

        private JObject Invoke(string methodName, JArray arguments = null,
            string componentName = FixtureName, JToken instanceId = null)
        {
            var parameters = new JObject { ["instance_id"] = instanceId ?? _target.GetRawId(), ["method_name"] = methodName };
            if (arguments != null) parameters["arguments"] = arguments;
            if (componentName != null) parameters["component_name"] = componentName;

            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "invoke_method", ["params"] = parameters };
            return JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString(Formatting.None)));
        }

        private JObject InvokeSuccess(string methodName, JArray arguments = null,
            string componentName = FixtureName, JToken instanceId = null)
        {
            JObject response = Invoke(methodName, arguments, componentName, instanceId);
            Assert.IsNull(response["error"], response.ToString(Formatting.None));
            var result = (JObject)response["result"];
            Assert.AreEqual("Success", (string)result["status"], response.ToString(Formatting.None));
            return result;
        }

        private string InvokeError(string methodName, JArray arguments = null,
            string componentName = FixtureName, JToken instanceId = null)
        {
            JObject response = Invoke(methodName, arguments, componentName, instanceId);
            Assert.IsNotNull(response["error"], response.ToString(Formatting.None));
            Assert.IsNull(response["result"], response.ToString(Formatting.None));
            return (string)response["error"]["message"];
        }

        [Test]
        public void Void_ReturnsStatusOnly()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.DoNothing));
            AssertNoResult(answer);
            Assert.AreEqual(1, _fixture.Calls);
        }

        [TestCase(nameof(InvokeMethodFixture.ReturnsInt), "5")]
        [TestCase(nameof(InvokeMethodFixture.ReturnsLong), "9")]
        [TestCase(nameof(InvokeMethodFixture.ReturnsFloat), "1.5")]
        [TestCase(nameof(InvokeMethodFixture.ReturnsDouble), "2.5")]
        [TestCase(nameof(InvokeMethodFixture.ReturnsBool), "true")]
        [TestCase(nameof(InvokeMethodFixture.ReturnsString), "\"hi\"")]
        public void Primitive_ReturnsResult(string methodName, string expected)
        {
            AssertResult(expected, InvokeSuccess(methodName));
        }

        [Test]
        public void NullResult_ReturnsNull()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.ReturnsNull));
            Assert.IsTrue(answer.ContainsKey("result"), answer.ToString(Formatting.None));
            Assert.AreEqual(JTokenType.Null, answer["result"].Type);
        }

        [Test]
        public void List_ReturnsArrayInResult()
        {
            AssertResult("[\"a\",\"b\"]", InvokeSuccess(nameof(InvokeMethodFixture.ReturnsList)));
        }

        [Test]
        public void Vector3_ReturnsFieldsAtTopLevel()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.ReturnsVector3));
            AssertNumber(1, answer, "x");
            AssertNumber(2, answer, "y");
            AssertNumber(3, answer, "z");
            AssertNoResult(answer);
        }

        [Test]
        public void Vector2_ReturnsFieldsAtTopLevel()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.ReturnsVector2));
            AssertNumber(4, answer, "x");
            AssertNumber(5, answer, "y");
            AssertNoResult(answer);
        }

        [Test]
        public void PlainObject_ReturnsFieldsAtTopLevel()
        {
            JObject answer = InvokeSuccess(nameof(InvokeMethodFixture.ReturnsPayload));
            AssertNumber(3, answer, "score");
            Assert.AreEqual("a", (string)answer["label"]);
            AssertNoResult(answer);
        }

        [Test]
        public void PrivateMethod_IsCallable()
        {
            AssertResult("5", InvokeSuccess("AddOne", new JArray(4)));
        }

        [Test]
        public void PropertyGetter_IsCallable()
        {
            _fixture.Level = 4;
            AssertResult("4", InvokeSuccess("get_Level"));
        }

        [Test]
        public void PropertySetter_IsCallable()
        {
            JObject answer = InvokeSuccess("set_Level", new JArray(9));
            Assert.AreEqual(9, _fixture.Level);
            AssertNoResult(answer);
        }

        [Test]
        public void NullArgument_IsPassed()
        {
            InvokeSuccess(nameof(InvokeMethodFixture.TakesReference), new JArray(JValue.CreateNull()));
            Assert.AreEqual(1, _fixture.Calls);
            Assert.AreEqual("null", _fixture.LastArgument);
        }

        [Test]
        public void Vector2FromObject_IsConverted()
        {
            var vector = new JObject { ["x"] = 1, ["y"] = 2 };
            AssertNumber(3, InvokeSuccess(nameof(InvokeMethodFixture.SumVector2), new JArray(vector)), "result");
        }

        [Test]
        public void Vector3FromObject_IsConverted()
        {
            var vector = new JObject { ["x"] = 1, ["y"] = 2, ["z"] = 3 };
            AssertNumber(6, InvokeSuccess(nameof(InvokeMethodFixture.SumVector3), new JArray(vector)), "result");
        }

        [Test]
        public void EnumByName_IsConverted()
        {
            AssertResult("\"On\"", InvokeSuccess(nameof(InvokeMethodFixture.TakesMode), new JArray("On")));
        }

        [Test]
        public void EnumByNumber_IsConverted()
        {
            AssertResult("\"Turbo\"", InvokeSuccess(nameof(InvokeMethodFixture.TakesMode), new JArray(7)));
        }

        [Test]
        public void Overload_IsChosenByArgumentType()
        {
            AssertResult("\"int\"", InvokeSuccess(nameof(InvokeMethodFixture.Pick), new JArray(5)));
            AssertResult("\"string\"", InvokeSuccess(nameof(InvokeMethodFixture.Pick), new JArray("5")));
        }

        [Test]
        public void WithoutComponentName_CallsTheGameObject()
        {
            // Only a GameObject has activeSelf, so a call that reaches a component instead fails.
            AssertResult("true", InvokeSuccess("get_activeSelf", componentName: null));
        }

        [Test]
        public void InstanceIdAsDecimalString_IsAccepted()
        {
            string id = _target.GetRawId().ToString(CultureInfo.InvariantCulture);
            AssertResult("5", InvokeSuccess(nameof(InvokeMethodFixture.ReturnsInt), instanceId: id));
        }

        [Test]
        public void InnerExceptionMessage_IsReturned()
        {
            LogAssert.ignoreFailingMessages = true; // The exception may also be in the Console.
            StringAssert.StartsWith("Method invocation failed: boom", InvokeError(nameof(InvokeMethodFixture.Throws)));
        }

        [Test]
        public void BadArgument_IsAnErrorAndDoesNotCall()
        {
            string message = InvokeError(nameof(InvokeMethodFixture.SumVector2), new JArray("x"));
            StringAssert.StartsWith("Failed to convert argument 0", message);
            Assert.AreEqual(0, _fixture.Calls);
        }

        [Test]
        public void UnknownMethod_IsAnErrorThatNamesIt()
        {
            StringAssert.StartsWith("Method 'NoSuchMethod' with 0 parameters not found", InvokeError("NoSuchMethod"));
        }

        [Test]
        public void WrongArgumentCount_IsAnErrorAndDoesNotCall()
        {
            string message = InvokeError(nameof(InvokeMethodFixture.DoNothing), new JArray(1));
            StringAssert.StartsWith("Method 'DoNothing' with 1 parameters not found", message);
            Assert.AreEqual(0, _fixture.Calls);
        }

        [Test]
        public void MissingComponent_IsAnErrorThatNamesIt()
        {
            string message = InvokeError(nameof(InvokeMethodFixture.ReturnsInt), componentName: "BoxCollider");
            StringAssert.Contains("BoxCollider", message);
        }

        [Test]
        public void DeadInstanceId_SaysGameObjectNotFound()
        {
            var dead = new GameObject("InvokeMethodDeadTarget");
            var id = dead.GetRawId();
            Object.DestroyImmediate(dead);
            StringAssert.StartsWith("GameObject not found", InvokeError("get_name", componentName: null, instanceId: id));
        }

        private static void AssertResult(string expectedJson, JObject answer)
        {
            Assert.IsTrue(JToken.DeepEquals(JToken.Parse(expectedJson), answer["result"]), answer.ToString(Formatting.None));
        }

        private static void AssertNumber(float expected, JObject answer, string key)
        {
            Assert.IsNotNull(answer[key], answer.ToString(Formatting.None));
            Assert.AreEqual(expected, (float)answer[key], 0.0001f);
        }

        private static void AssertNoResult(JObject answer)
        {
            Assert.IsFalse(answer.ContainsKey("result"), answer.ToString(Formatting.None));
        }
    }

    // Form 2 (top-level, in this file): in a file of its own name Unity refuses to add it, because that file is an editor script.
    [AddComponentMenu("")]
    public partial class InvokeMethodFixture : MonoBehaviour
    {
        public int Calls;
        public string LastArgument;

        public int Level { get; set; }

        public void DoNothing() => Calls++;

        public int ReturnsInt() => 5;
        public long ReturnsLong() => 9L;
        public float ReturnsFloat() => 1.5f;
        public double ReturnsDouble() => 2.5;
        public bool ReturnsBool() => true;
        public string ReturnsString() => "hi";

        public string ReturnsNull() => null;
        public List<string> ReturnsList() => new List<string> { "a", "b" };
        public Vector3 ReturnsVector3() => new Vector3(1, 2, 3);
        public Vector2 ReturnsVector2() => new Vector2(4, 5);
        public InvokePayload ReturnsPayload() => new InvokePayload();

        private int AddOne(int value)
        {
            Record(value);
            return value + 1;
        }

        public void TakesReference(InvokePayload value) => Record(value);

        public float SumVector2(Vector2 value)
        {
            Record(value);
            return value.x + value.y;
        }

        public float SumVector3(Vector3 value)
        {
            Record(value);
            return value.x + value.y + value.z;
        }

        public string TakesMode(InvokeMode mode)
        {
            Record(mode);
            return mode.ToString();
        }

        public string Pick(int value)
        {
            Record(value);
            return "int";
        }

        public string Pick(string value)
        {
            Record(value);
            return "string";
        }

        public void Throws() => throw new InvalidOperationException("boom");

        private void Record(object argument)
        {
            Calls++;
            LastArgument = argument == null ? "null" : Convert.ToString(argument, CultureInfo.InvariantCulture);
        }
    }

    public class InvokePayload
    {
        public int score = 3;
        public string label = "a";
    }

    public enum InvokeMode { Off, On, Turbo = 7 }
}
