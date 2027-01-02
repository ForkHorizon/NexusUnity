// Reads that could end or block the Editor, change the scene, or lose the whole answer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public partial class ReadFieldsSafetyTests
    {
        private const string PrefabPath = "Assets/NexusReadFieldsSafety.prefab";

        private GameObject _root;
        private ReadFieldsFixture _probe;

        [SetUp]
        public void CreateProbe()
        {
            MCPServerMethods.Init();
            _root = new GameObject("nexus-read-safety");
            _probe = _root.AddComponent<ReadFieldsFixture>();
        }

        [TearDown]
        public void DestroyProbe()
        {
            Object.DestroyImmediate(_root);
            AssetDatabase.DeleteAsset(PrefabPath);
        }

        private static JObject Ask(JObject parameters)
        {
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "component_values", ["params"] = parameters };
            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));
            return answer["result"] as JObject ?? throw new AssertionException(answer.ToString());
        }

        private JObject Read(string name) =>
            Ask(new JObject { ["instance_id"] = _root.GetRawId(), ["component_name"] = nameof(MonoBehaviour), ["fields"] = new JArray(name) });

        private void AssertRefused(string name, string code, string message)
        {
            var note = new JObject { ["code"] = code, ["message"] = message };
            var expected = new JObject { [name] = null, ["$notes"] = new JObject { [name] = note } };
            Assert.AreEqual(expected.ToString(), Read(name).ToString());
        }

        private ref struct StackOnly { public int value; }

        private sealed class RefMembers
        {
            private readonly int[] _items = { 1, 2 };

            public StackOnly Custom => new StackOnly { value = 4 };
            public Span<int> Window => _items;
            public ref int First => ref _items[0];
        }

        // Without the check Unity itself ends at the first case, with an assertion in Mono.
        [TestCase("any.Custom", "StackOnly")]
        [TestCase("any.Custom.value", "StackOnly")]
        [TestCase("any.Window.Length", "Span`1")]
        [TestCase("any.First", "Int32&")]
        public void RefValue_IsRefusedBeforeItIsRead(string name, string type)
        {
            _probe.any = new RefMembers();
            string failed = string.Join(".", name.Split('.').Take(2));
            AssertRefused(name, "getter_failed", $"The getter of '{failed}' threw NotSupportedException: Reflection cannot read a value of the type {type}.");
        }

        private static async Task<int> DoubleOf(Task<int> source) => await source * 2;

        private static IEnumerable<TestCaseData> Tasks()
        {
            yield return new TestCaseData((Func<Task<int>, object>)(source => source), 4).SetName("Result_OfATask_IsReadWhenItIsDone");
            yield return new TestCaseData((Func<Task<int>, object>)(source => new ValueTask<int>(source)), 4).SetName("Result_OfAValueTask_IsReadWhenItIsDone");
            yield return new TestCaseData((Func<Task<int>, object>)DoubleOf, 8).SetName("Result_OfAnAsyncMethod_IsReadWhenItIsDone");
        }

        [TestCaseSource(nameof(Tasks))]
        public void Result_IsReadWhenItIsDone(Func<Task<int>, object> make, int result)
        {
            // Without Unity's context the async method goes on at once, on the thread that ends its source.
            SynchronizationContext unity = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                var source = new TaskCompletionSource<int>();
                _probe.any = make(source.Task);
                // Without the check the read waits for this timer, and then gives the number.
                using (new Timer(_ => source.TrySetResult(4), null, 3000, Timeout.Infinite))
                    AssertRefused("any.Result", "blocked_getter",
                        "'any.Result' was not read: the task has not finished, and the Editor would wait for it. Read 'any.IsCompleted'.");

                source.TrySetResult(4);
                Assert.AreEqual(new JObject { ["any.Result"] = result }.ToString(), Read("any.Result").ToString());
            }
            finally { SynchronizationContext.SetSynchronizationContext(unity); }
        }

        private static readonly string[] PackageGetters =
        {
            "UnityEngine.EventSystems.StandaloneInputModule input inputOverride",
            "UnityEngine.Rendering.Volume profile sharedProfile",
            "TMPro.TextMeshPro meshFilter m_meshFilter",
            "TMPro.TextMeshPro fontMaterial fontSharedMaterial",
            "TMPro.TextMeshPro fontMaterials fontSharedMaterials",
            "TMPro.TextMeshPro spriteAnimator m_spriteAnimator",
            "TMPro.TMP_SubMesh meshFilter m_meshFilter",
            "TMPro.TMP_SubMesh material sharedMaterial",
            "TMPro.TMP_SubMeshUI material sharedMaterial"
        };

        [Test]
        public void GettersOfInstalledPackages_AreNotCalled()
        {
            var wrong = new List<string>();
            int installed = 0;
            foreach (string[] entry in PackageGetters.Select(line => line.Split(' ')))
            {
                Type type = MCPServerMethods.FindType(entry[0]);
                if (type == null) continue;
                installed++;
                TestContext.WriteLine($"{entry[0]}.{entry[1]}");
                if (!IsRefusedWithoutAChange(type, entry[1], entry[2])) wrong.Add($"{entry[0]}.{entry[1]}");
            }
            CollectionAssert.IsEmpty(wrong);
            if (installed == 0) Assert.Ignore("This project has neither uGUI (with TextMesh Pro) nor a render pipeline.");
        }

        private bool IsRefusedWithoutAChange(Type type, string name, string instead)
        {
            // Inactive, so that the component does not set itself up, as in a closed panel.
            var target = new GameObject("target");
            target.transform.SetParent(_root.transform);
            target.SetActive(false);
            Component component = target.AddComponent(type);
            _probe.any = component;
            (int, int, int) State() => (target.GetComponents<Component>().Length, EditorUtility.GetDirtyCount(target), EditorUtility.GetDirtyCount(component));
            var before = State();

            // Behind a path, because a serialized field such as m_fontMaterial would answer for the short name.
            JToken note = Read($"any.{name}")["$notes"]?[$"any.{name}"];
            string code = (string)Read($"any.{instead}")["$notes"]?[$"any.{instead}"]?["code"];
            return before.Equals(State())
                && (string)note?["message"] == $"'any.{name}' was not read: this getter changes the object. Read 'any.{instead}'."
                && code != "unknown_member" && code != "blocked_getter";
        }

        [Test]
        public void Subtree_LeavesOutAMissingScript()
        {
            var source = new GameObject("Source");
            source.AddComponent(MCPServerMethods.FindType("UnityEngine.InputSystem.PlayerInput"));
            new GameObject("Below").transform.SetParent(source.transform);
            try { PrefabUtility.SaveAsPrefabAsset(source, PrefabPath); }
            finally { Object.DestroyImmediate(source); }
            string text = File.ReadAllText(PrefabPath);
            int guid = text.IndexOf("guid: ", text.IndexOf("m_Script:", StringComparison.Ordinal), StringComparison.Ordinal) + "guid: ".Length;
            File.WriteAllText(PrefabPath, text.Remove(guid, 32).Insert(guid, "0123456789abcdef0123456789abcdef"));
            AssetDatabase.ImportAsset(PrefabPath, ImportAssetOptions.ForceSynchronousImport);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            Assert.AreEqual(1, prefab.GetComponents<Component>().Count(component => component == null), "the prefab has no missing script");

            JObject answer = Ask(new JObject
            {
                ["instance_id"] = prefab.GetRawId(), ["component_name"] = "Component", ["fields"] = new JArray("gameObject.name"), ["include_children"] = true
            });
            Assert.AreEqual(2, (int)answer["total"], answer.ToString());
            CollectionAssert.AreEqual(new[] { "", "Below" }, answer["rows"].Select(row => (string)row["child"]));
        }
    }
}
