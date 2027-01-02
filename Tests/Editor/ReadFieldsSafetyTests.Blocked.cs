// Which getters are refused: the ones that change the object, and not harmless ones of the same name.
using System;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

// Has the name of the uGUI class, which these tests do not reference, so that the entry of that class holds for it.
namespace UnityEngine.EventSystems
{
    internal class BaseInputModule
    {
        public virtual string input => throw new InvalidOperationException("the getter ran");
    }
}

namespace UnityMCP.Editor.Tests
{
    public partial class ReadFieldsSafetyTests
    {
        private class Inherits : UnityEngine.EventSystems.BaseInputModule { }

        private sealed class Overrides : Inherits { public override string input => base.input; }

        private class Hides : UnityEngine.EventSystems.BaseInputModule { public new virtual string input => "mine"; }

        private sealed class OverridesTheHidingOne : Hides { public override string input => "theirs"; }

        [TestCase(typeof(Inherits), null)]
        [TestCase(typeof(Overrides), null)]
        [TestCase(typeof(Hides), "mine")]
        [TestCase(typeof(OverridesTheHidingOne), "theirs")]
        public void BlockedGetter_HoldsForOverridesButNotForAHidingProperty(Type type, string value)
        {
            _probe.any = Activator.CreateInstance(type, true);
            if (value == null) AssertRefused("any.input", "blocked_getter", "'any.input' was not read: this getter changes the object. Read 'any.inputOverride'.");
            else Assert.AreEqual(new JObject { ["any.input"] = value }.ToString(), Read("any.input").ToString());
        }

        private sealed class UsedSource : IValueTaskSource<int>
        {
            public ValueTaskSourceStatus GetStatus(short token) => throw new InvalidOperationException("already used");
            public int GetResult(short token) => throw new InvalidOperationException("already used");
            public void OnCompleted(Action<object> continuation, object state, short token, ValueTaskSourceOnCompletedFlags flags) { }
        }

        [Test]
        public void Result_OfAUsedValueTask_GivesANote()
        {
            _probe.any = new ValueTask<int>(new UsedSource(), 0);
            AssertRefused("any.Result", "getter_failed", "The getter of 'any.Result' threw InvalidOperationException: already used");
        }

        [TestCase("UnityEngine.UI.Image")]
        [TestCase("UnityEngine.UI.RawImage")]
        [TestCase("UnityEngine.UI.Text")]
        [TestCase("TMPro.TextMeshProUGUI")]
        public void CanvasRenderer_IsReadWhereItExists(string typeName)
        {
            GameObject target = InactiveWith(typeName);
            var renderer = target.GetComponent<CanvasRenderer>();
            int count = target.GetComponents<Component>().Length;
            var expected = new JObject { ["instance_id"] = renderer.GetRawId(), ["name"] = "target", ["type"] = "CanvasRenderer" };
            Assert.AreEqual(new JObject { ["any.canvasRenderer"] = expected }.ToString(), Read("any.canvasRenderer").ToString());
            Assert.AreEqual(count, target.GetComponents<Component>().Length);
        }

        [Test]
        public void CanvasRenderer_IsNotReadWhereItIsMissing()
        {
            // The text for 3D scenes is a Graphic too, and has a MeshRenderer. Its getter would keep "missing" for good.
            GameObject target = InactiveWith("TMPro.TextMeshPro");
            int count = target.GetComponents<Component>().Length;
            JObject missing = Read("any.canvasRenderer");
            Assert.AreEqual(count, target.GetComponents<Component>().Length);

            var added = target.AddComponent<CanvasRenderer>();
            JToken found = Read("any.canvasRenderer")["any.canvasRenderer"];
            Assert.AreEqual(JTokenType.Object, found.Type, "the graphic does not find the CanvasRenderer");
            Assert.AreEqual(added.GetRawId(), (int)found["instance_id"]);
            Assert.AreEqual("'any.canvasRenderer' was not read: the object has no CanvasRenderer, and the graphic would not find one that is added after this read.",
                (string)missing["$notes"]?["any.canvasRenderer"]?["message"]);
        }

        // Inactive, so that the component does not set itself up, as in a closed panel.
        private GameObject InactiveWith(string typeName)
        {
            Type type = MCPServerMethods.FindType(typeName);
            if (type == null) Assert.Ignore($"{typeName} is not in this project; it needs the package com.unity.ugui.");
            var target = new GameObject("target");
            target.transform.SetParent(_root.transform);
            target.SetActive(false);
            _probe.any = target.AddComponent(type);
            return target;
        }
    }
}
