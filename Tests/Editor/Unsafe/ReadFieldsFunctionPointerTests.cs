// A function pointer needs unsafe code, so this test has an assembly of its own and the other tests stay without it.
using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ReadFieldsFunctionPointerTests
    {
        // Without the check Unity itself ends, with an assertion in Mono.
        [TestCase("Function")]
        [TestCase("holder.Inside")]
        public void FunctionPointer_IsRefusedBeforeItIsRead(string name)
        {
            var target = new GameObject("nexus-read-pointer");
            try
            {
                target.AddComponent<FunctionPointerFixture>();
                var parameters = new JObject { ["instance_id"] = target.GetRawId(), ["component_name"] = nameof(FunctionPointerFixture), ["fields"] = new JArray(name, "Plain") };
                var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "component_values", ["params"] = parameters };
                JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));

                JToken note = answer["result"]?["$notes"]?[name];
                Assert.AreEqual("getter_failed", (string)note?["code"], answer.ToString());
                StringAssert.StartsWith($"The getter of '{name}' threw NotSupportedException: Reflection cannot read a value of the type ", (string)note["message"]);
                Assert.AreEqual(3, (int)answer["result"]["Plain"]);
            }
            finally { Object.DestroyImmediate(target); }
        }
    }

    [AddComponentMenu("")]
    public unsafe class FunctionPointerFixture : MonoBehaviour
    {
        [NonSerialized] public FunctionPointerHolder holder;

        public delegate*<int, int> Function => &Same;
        public int Plain => Same(3);

        internal static int Same(int value) => value;
    }

    public unsafe struct FunctionPointerHolder
    {
        public delegate*<int, int> Inside => &FunctionPointerFixture.Same;
    }
}
