// EditMode tests for component_values: member paths, notes, and one row per component of a subtree.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ReadFieldsTests
    {
        private const string PrefabPath = "Assets/NexusReadFields.prefab";
        private const string Fixture = nameof(ReadFieldsFixture);

        private GameObject _root;
        private ReadFieldsFixture _probe;

        [SetUp]
        public void CreateRoot()
        {
            MCPServerMethods.Init();
            _root = new GameObject("nexus-read-fields");
            _probe = _root.AddComponent<ReadFieldsFixture>();
            Assert.IsNotNull(_probe, "Unity refused the fixture");
        }

        [TearDown]
        public void DestroyRoot()
        {
            Object.DestroyImmediate(_root);
            AssetDatabase.DeleteAsset(PrefabPath);
        }

        private static JObject Send(JObject parameters) => JObject.Parse(MCPServerMethods.ProcessJsonRpc(
            new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "component_values", ["params"] = parameters }.ToString()));

        private static JObject CallRaw(JObject parameters)
        {
            JObject answer = Send(parameters);
            Assert.IsNull(answer["error"], answer.ToString());
            return (JObject)answer["result"];
        }

        private static JObject ReadOne(GameObject target, string component, params string[] fields) =>
            CallRaw(new JObject { ["instance_id"] = target.GetRawId(), ["component_name"] = component, ["fields"] = new JArray(fields) });

        // By the base type: on a second run in the same Editor Unity does not find a test component by its own name.
        private JObject Read(params string[] fields) => ReadOne(_root, nameof(MonoBehaviour), fields);

        private static JObject Subtree(GameObject start, string component, params string[] fields) => new JObject
        {
            ["instance_id"] = start.GetRawId(),
            ["component_name"] = component,
            ["fields"] = new JArray(fields),
            ["include_children"] = true
        };

        private static void AssertNote(JObject answer, string name, string code, string message)
        {
            Assert.IsTrue(answer.ContainsKey(name), answer.ToString());
            if (code != "list_cut") Assert.AreEqual(JTokenType.Null, answer[name].Type, answer.ToString());
            var expected = new JObject { ["code"] = code, ["message"] = message };
            Assert.IsTrue(JToken.DeepEquals(expected, answer["$notes"]?[name]), answer.ToString());
        }

        private static void AssertSame(JToken expected, JToken actual) =>
            Assert.IsTrue(JToken.DeepEquals(expected, actual), $"expected {expected}, got {actual}");

        private static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform);
            return child;
        }

        [Test]
        public void PrivateAndComputedMembers_AreRead()
        {
            JObject answer = Read("_secret", "secret", "Doubled", "_baseSecret", "Mode", "Level");
            AssertSame(new JObject
            {
                ["_secret"] = 7, ["secret"] = 7, ["Doubled"] = 14, ["_baseSecret"] = 5, ["Mode"] = "Second", ["Level"] = 5
            }, answer);
        }

        [Test]
        public void DottedPath_FollowsReferences()
        {
            _probe.next = Child(_root, "other").AddComponent<ReadFieldsFixture>();
            _probe.next.title = "second";
            _probe.numbers = new List<int> { 4, 5, 6 };
            _root.transform.localPosition = new Vector3(2, 0, 0);
            JObject answer = Read("next.title", "gameObject.name", "payload.count", "transform.localPosition.x", "numbers.Count", "numbers");
            AssertSame(JObject.Parse(
                "{'next.title':'second','gameObject.name':'nexus-read-fields','payload.count':3,'transform.localPosition.x':2.0,'numbers.Count':3,'numbers':[4,5,6]}"), answer);
        }

        [Test]
        public void ComputedAndSerializedValues_HaveTheSameForm()
        {
            _probe.tint = new Color(0.2f, 0.4f, 0.6f, 0.8f);
            JObject colors = Read("tint", "TintNow");
            Assert.AreEqual("#336699CC", (string)colors["tint"]);
            AssertSame(colors["tint"], colors["TintNow"]);

            _root.transform.localPosition = new Vector3(0.1f, 2, 3);
            JObject positions = ReadOne(_root, "Transform", "m_LocalPosition", "gameObject.transform.localPosition");
            AssertSame(JObject.Parse("{'x':0.1,'y':2.0,'z':3.0}"), positions["m_LocalPosition"]);
            AssertSame(positions["m_LocalPosition"], positions["gameObject.transform.localPosition"]);
        }

        [Test]
        public void SerializedFields_AnswerAsBefore()
        {
            _probe.title = "Shop";
            _probe.size = 1.5f;
            _probe.tint = Color.red;
            AssertSame(JObject.Parse("{'title':'Shop','size':1.5,'tint':'#FF0000FF'}"), Read("title", "size", "tint"));
        }

        [Test]
        public void UnknownMember_IsNullWithCloseNames()
        {
            _probe.next = _probe;
            JObject answer = Read("Dubled", "next.titel", "qqqqqqqqqq");
            AssertNote(answer, "Dubled", "unknown_member", "'Dubled' is not a member of ReadFieldsFixture. Close names: Doubled.");
            AssertNote(answer, "next.titel", "unknown_member", "'titel' is not a member of ReadFieldsFixture. Close names: title.");
            AssertNote(answer, "qqqqqqqqqq", "unknown_member", "'qqqqqqqqqq' is not a member of ReadFieldsFixture. get_schema lists the serialized fields.");
        }

        [TestCase("", "")]
        [TestCase(".", "")]
        [TestCase("title.", "")]
        [TestCase("title..Length", "")]
        [TestCase("$notes", "$notes")]
        [TestCase("numbers[0]", "numbers[0]")]
        [TestCase("Item", "Item")]
        [TestCase("GetHashCode", "GetHashCode")]
        public void NameThatIsNoMember_IsNullWithANote(string name, string part)
        {
            _probe.title = "Shop";
            _probe.numbers = new List<int> { 1 };
            JToken note = Read(name)["$notes"]?[name];
            Assert.AreEqual("unknown_member", (string)note?["code"]);
            StringAssert.StartsWith($"'{part}' is not a member of ", (string)note["message"]);
        }

        [Test]
        public void NullInThePath_IsNullWithANote()
        {
            const string message = "'next' is null, so 'next.title' has no value.";
            AssertNote(Read("next.title"), "next.title", "null_in_path", message);

            GameObject other = Child(_root, "other");
            _probe.next = other.AddComponent<ReadFieldsFixture>();
            _probe.any = _probe.next;
            Object.DestroyImmediate(other);
            JObject answer = Read("next.title", "next", "any", "any.next.title");
            AssertNote(answer, "next.title", "null_in_path", message);
            AssertNote(answer, "any.next.title", "null_in_path", "'any' is null, so 'any.next.title' has no value.");
            Assert.AreEqual(JTokenType.Null, answer["next"].Type);
            Assert.AreEqual(JTokenType.Null, answer["any"].Type);
            Assert.AreEqual(2, answer["$notes"].Count(), answer.ToString());
        }

        [Test]
        public void GetterThatThrows_GivesANoteAndNoLog()
        {
            _probe.title = "Shop";
            _probe.any = new ThrowingList();
            var lines = new List<string>();
            void Collect(string text, string stack, LogType type)
            {
                if (type != LogType.Log) lines.Add(text);
            }

            JObject answer;
            Application.logMessageReceived += Collect;
            try { answer = Read("Broken", "title", "any"); }
            finally { Application.logMessageReceived -= Collect; }

            AssertNote(answer, "Broken", "getter_failed", "The getter of 'Broken' threw InvalidOperationException: boom");
            AssertNote(answer, "any", "getter_failed", "The getter of 'any' threw InvalidOperationException: " + new string('x', 200));
            Assert.AreEqual("Shop", (string)answer["title"]);
            CollectionAssert.IsEmpty(lines);
        }

        [Test]
        public void MemberThatReflectionCannotRead_GivesANote()
        {
            JObject answer = Read("Shared", "title");
            Assert.AreEqual("getter_failed", (string)answer["$notes"]?["Shared"]?["code"], answer.ToString());
            Assert.AreEqual(1, answer["$notes"].Count());
        }

        private sealed class ThrowingList : List<int>, System.Collections.IEnumerable
        {
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
                throw new InvalidOperationException(new string('x', 300));
        }

        [Test]
        public void OnlyNamedGettersRun()
        {
            Read("title");
            Assert.AreEqual(0, _probe.GetterCalls);
            Read("Counted", "Counted");
            Assert.AreEqual(1, _probe.GetterCalls);
        }

        [Test]
        public void BlockedGetter_IsNotCalled()
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(_root.transform);
            var renderer = cube.GetComponent<MeshRenderer>();
            Material shared = renderer.sharedMaterial;
            Mesh mesh = cube.GetComponent<MeshFilter>().sharedMesh;
            _probe.any = renderer;

            const string refused = "was not read: this getter changes the object. Read";
            AssertNote(ReadOne(cube, "MeshRenderer", "material"), "material", "blocked_getter", $"'material' {refused} 'sharedMaterial'.");
            AssertNote(ReadOne(cube, "MeshFilter", "mesh.name"), "mesh.name", "blocked_getter", $"'mesh' {refused} 'sharedMesh'.");
            AssertNote(ReadOne(cube, "BoxCollider", "material.name"), "material.name", "blocked_getter", $"'material' {refused} 'sharedMaterial'.");
            AssertNote(Read("any.materials.Length"), "any.materials.Length", "blocked_getter", $"'any.materials' {refused} 'any.sharedMaterials'.");
            Assert.AreSame(shared, renderer.sharedMaterial);
            Assert.AreSame(mesh, cube.GetComponent<MeshFilter>().sharedMesh);
        }

        [Test]
        public void ObjectsAndLongLists_HaveANote()
        {
            _probe.numbers = Enumerable.Range(0, 57).ToList();
            JObject answer = Read("payload", "numbers");
            AssertNote(answer, "payload", "not_a_value", "'payload' is an object of type ReadFieldsPayload. Name one of its members, for example 'payload.count'.");
            AssertNote(answer, "numbers", "list_cut", "'numbers' has 57 items; the first 20 are shown.");
            AssertSame(new JArray(Enumerable.Range(0, 20)), answer["numbers"]);
        }

        [Test]
        public void ListOfObjects_IsNullWithANote()
        {
            _probe.payloads = new List<ReadFieldsPayload> { new ReadFieldsPayload(), new ReadFieldsPayload() };
            AssertNote(Read("payloads"), "payloads", "not_a_value", "'payloads' is a list that cannot be shown: item 0 is an object of type ReadFieldsPayload.");
            _probe.any = new object[] { 1, new[] { 2 } };
            AssertNote(Read("any"), "any", "not_a_value", "'any' is a list that cannot be shown: item 1 is an object of type Int32[].");

            _probe.payloads = new List<ReadFieldsPayload> { null, null };
            AssertSame(JObject.Parse("{'payloads':[null,null]}"), Read("payloads"));
        }

        private static IEnumerable<TestCaseData> Values()
        {
            TestCaseData Case(object value, string json) => new TestCaseData(value, json).SetName($"Value_{value.GetType().Name}_HasItsForm");
            yield return Case(true, "true");
            yield return Case('x', "'x'");
            yield return Case((byte)3, "3");
            yield return Case(ulong.MaxValue, "18446744073709551615");
            yield return Case(0.1, "0.1");
            yield return Case(1.5m, "1.5");
            yield return Case(float.NaN, "'NaN'");
            yield return Case(new Color32(255, 0, 0, 128), "'#FF000080'");
            yield return Case(new Vector2(1, 2), "{'x':1.0,'y':2.0}");
            yield return Case(new Vector4(1, 2, 3, 4), "{'x':1.0,'y':2.0,'z':3.0,'w':4.0}");
            yield return Case(new Vector2Int(1, 2), "{'x':1,'y':2}");
            yield return Case(new Vector3Int(1, 2, 3), "{'x':1,'y':2,'z':3}");
            yield return Case(Quaternion.identity, "{'x':0.0,'y':0.0,'z':0.0,'w':1.0}");
            yield return Case(new Rect(1, 2, 3, 4), "{'x':1.0,'y':2.0,'width':3.0,'height':4.0}");
            yield return Case(new RectInt(1, 2, 3, 4), "{'x':1,'y':2,'width':3,'height':4}");
            yield return Case(new Bounds(Vector3.one, Vector3.zero), "{'center':{'x':1.0,'y':1.0,'z':1.0},'size':{'x':0.0,'y':0.0,'z':0.0}}");
            yield return Case(new BoundsInt(1, 2, 3, 4, 5, 6), "{'position':{'x':1,'y':2,'z':3},'size':{'x':4,'y':5,'z':6}}");
            yield return Case((LayerMask)32, "32");
            yield return Case(TimeSpan.FromSeconds(90), "'00:01:30'");
            yield return Case(new[] { 1.5f, 2f }, "[1.5,2.0]");
        }

        [TestCaseSource(nameof(Values))]
        public void Value_HasItsForm(object value, string json)
        {
            _probe.any = value;
            JObject answer = Read("any");
            Assert.IsFalse(answer.ContainsKey("$notes"), answer.ToString());
            AssertSame(JToken.Parse(json), answer["any"]);
        }

        [Test]
        public void UnityObject_IsAReference()
        {
            _probe.any = _root;
            var expected = new JObject { ["instance_id"] = _root.GetRawId(), ["name"] = "nexus-read-fields", ["type"] = "GameObject" };
            AssertSame(expected, Read("any")["any"]);
        }

        [Test]
        public void TypesThatCannotBeShown_EndWithANote()
        {
            foreach (object value in new object[] { new Dictionary<string, int>(), new AnimationCurve(), new Gradient(), typeof(int), new Action(DestroyRoot) })
            {
                _probe.any = value;
                Assert.AreEqual("not_a_value", (string)Read("any")["$notes"]?["any"]?["code"], value.GetType().Name);
            }
        }

        [Test]
        public void Subtree_ReturnsOneRowPerComponent()
        {
            _probe.title = "a";
            GameObject child = Child(_root, "Buy");
            child.AddComponent<ReadFieldsFixture>().title = "b";
            GameObject icon = Child(child, "Icon");
            icon.AddComponent<ReadFieldsFixture>().title = "c";
            icon.AddComponent<ReadFieldsFixture>().title = "d";
            icon.SetActive(false);

            JObject answer = CallRaw(Subtree(_root, Fixture, "title", "Doubled", "title"));
            JObject Row(string path, GameObject target, string title) =>
                new JObject { ["child"] = path, ["instance_id"] = target.GetRawId(), ["values"] = new JArray(title, 14) };
            JObject Inactive(string title)
            {
                JObject row = Row("Buy/Icon", icon, title);
                row["active"] = false;
                return row;
            }
            AssertSame(new JObject
            {
                ["status"] = "Success", ["root"] = "nexus-read-fields", ["fields"] = new JArray("title", "Doubled"), ["total"] = 4,
                ["rows"] = new JArray(Row("", _root, "a"), Row("Buy", child, "b"), Inactive("c"), Inactive("d"))
            }, answer);

            JObject below = CallRaw(Subtree(child, "UnityMCP.Editor.Tests." + Fixture, "title"));
            Assert.AreEqual("nexus-read-fields/Buy", (string)below["root"]);
            CollectionAssert.AreEqual(new[] { "", "Icon", "Icon" }, below["rows"].Select(row => (string)row["child"]));
            Assert.IsNull(below["rows"][0]["type"]);
        }

        [Test]
        public void Subtree_OfAPrefabFile_KnowsWhatIsActive()
        {
            var source = new GameObject("Source", typeof(BoxCollider));
            GameObject off = Child(source, "Off");
            off.AddComponent<BoxCollider>();
            off.SetActive(false);
            try { PrefabUtility.SaveAsPrefabAsset(source, PrefabPath); }
            finally { Object.DestroyImmediate(source); }

            JObject answer = CallRaw(Subtree(AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath), "BoxCollider", "m_IsTrigger"));
            Assert.AreEqual("NexusReadFields", (string)answer["root"]);
            Assert.AreEqual(2, answer["rows"].Count());
            Assert.IsNull(answer["rows"][0]["active"]);
            Assert.AreEqual("Off", (string)answer["rows"][1]["child"]);
            Assert.AreEqual(false, (bool?)answer["rows"][1]["active"]);
        }

        [Test]
        public void Subtree_FindsDerivedTypes()
        {
            Child(_root, "Box").AddComponent<BoxCollider>();
            Child(_root, "Ball").AddComponent<SphereCollider>();
            foreach (string name in new[] { "Collider", "UnityEngine.Collider" })
            {
                JObject answer = CallRaw(Subtree(_root, name, "isTrigger"));
                CollectionAssert.AreEqual(new[] { "BoxCollider", "SphereCollider" }, answer["rows"].Select(row => (string)row["type"]));
            }
        }

        [Test]
        public void Subtree_CountsNotes()
        {
            Child(_root, "One").AddComponent<ReadFieldsFixture>();
            Child(_root, "Two").AddComponent<ReadFieldsFixture>().next = _probe;
            JObject answer = CallRaw(Subtree(_root, Fixture, "next.title", "title"));
            AssertSame(new JObject
            {
                ["next.title"] = new JObject { ["code"] = "null_in_path", ["message"] = "'next' is null, so 'next.title' has no value.", ["rows"] = 2 }
            }, answer["field_notes"]);
        }

        [Test]
        public void Subtree_StopsAtMaxResults()
        {
            Child(_root, "One").AddComponent<ReadFieldsFixture>();
            Child(_root, "Two").AddComponent<ReadFieldsFixture>();
            JObject call = Subtree(_root, Fixture, "title");
            call["max_results"] = 2;
            JObject answer = CallRaw(call);
            Assert.AreEqual(2, answer["rows"].Count());
            Assert.AreEqual(3, (int)answer["total"]);
            Assert.AreEqual(2, (int)answer["returned"]);
            Assert.AreEqual(true, (bool?)answer["truncated"]);
            Assert.AreEqual("Showing 2 of 3. Raise max_results (at most 500) or start at a child object.", (string)answer["hint"]);

            call["max_results"] = 3;
            Assert.IsFalse(CallRaw(call).ContainsKey("truncated"));
            call["max_results"] = -1;
            Assert.AreEqual(1, CallRaw(call)["rows"].Count());
        }

        [Test]
        public void Subtree_StopsAtTheSizeLimit()
        {
            for (int i = 1; i < 100; i++) Child(_root, $"Row ({i})").AddComponent<ReadFieldsFixture>();
            foreach (var probe in _root.GetComponentsInChildren<ReadFieldsFixture>()) probe.title = new string('x', 1000);

            JObject call = Subtree(_root, Fixture, "title");
            JObject answer = CallRaw(call);
            int shown = answer["rows"].Count();
            int length = answer["rows"].ToString(Formatting.None).Length;
            Assert.Less(shown, 100);
            Assert.Greater(length, 20000);
            Assert.Less(length, 22000);
            string hint = $"Showing {shown} of 100, because the answer is long. Name fewer fields or start at a child object.";
            Assert.AreEqual(hint, (string)answer["hint"]);

            call["max_results"] = shown;
            Assert.AreEqual(hint, (string)CallRaw(call)["hint"], "the same row reaches both limits");
            call["max_results"] = shown - 1;
            StringAssert.Contains("Raise max_results", (string)CallRaw(call)["hint"]);
        }

        [Test]
        public void Subtree_Errors()
        {
            GameObject gone = Child(_root, "gone");
            JObject call = Subtree(gone, Fixture, "title");
            string id = call["instance_id"].ToString();
            Object.DestroyImmediate(gone);
            string error = (string)Send(call)["error"]?["message"];
            StringAssert.Contains("GameObject", error);
            StringAssert.Contains(id, error);
            StringAssert.Contains("not found", error);

            foreach (string name in new[] { "Imagee", "Rect", "IReadFieldsNothing" })
                Assert.AreEqual($"Component type '{name}' not found. Nothing was read.", (string)Send(Subtree(_root, name, "title"))["error"]?["message"]);
            Assert.AreEqual("fields array is required", (string)Send(Subtree(_root, Fixture))["error"]?["message"]);

            JObject none = CallRaw(Subtree(_root, "Light", "color"));
            Assert.AreEqual(0, (int)none["total"]);
            Assert.AreEqual(0, ((JArray)none["rows"]).Count);
        }

        [Test]
        public void HundredRowsThreeFields_FitIn12000Chars()
        {
            Object.DestroyImmediate(_probe);
            for (int i = 0; i < 100; i++) Child(Child(_root, $"Row ({i})"), "Label").AddComponent<ReadFieldsFixture>().title = $"Level {i}";
            JObject answer = CallRaw(Subtree(_root, Fixture, "title", "size", "tint"));
            int length = answer.ToString(Formatting.None).Length;
            TestContext.WriteLine($"100 rows with three fields: {length} characters");
            Assert.AreEqual(100, answer["rows"].Count());
            Assert.IsFalse(answer.ContainsKey("truncated"));
            Assert.LessOrEqual(length, 12000);
        }

        [Test]
        public void Reading_DoesNotMarkTheScene()
        {
            var collider = _root.AddComponent<BoxCollider>();
            (int, int, bool) State() => (EditorUtility.GetDirtyCount(_root), EditorUtility.GetDirtyCount(collider), _root.scene.isDirty);
            var before = State();
            ReadOne(_root, "BoxCollider", "m_IsTrigger", "center", "bounds", "gameObject.name");
            CallRaw(new JObject
            {
                ["instance_id"] = _root.GetRawId(), ["component_name"] = "BoxCollider", ["fields"] = new JArray("m_IsTrigger", "bounds"), ["include_children"] = true
            });
            Assert.AreEqual(before, State());
        }
    }

    // In this file and not in one of its own: Unity refuses a component whose file has its name, as an editor script.
    [AddComponentMenu("")]
    public class ReadFieldsFixture : ReadFieldsFixtureBase
    {
        public string title;
        public float size;
        public Color tint;
        public ReadFieldsFixture next;
        [NonSerialized] public List<int> numbers;
        [NonSerialized] public ReadFieldsPayload payload = new ReadFieldsPayload();
        [NonSerialized] public List<ReadFieldsPayload> payloads;
        [NonSerialized] public object any;
        private int _secret = 7;

        public int Doubled => _secret * 2;
        public Color TintNow => tint;
        public int GetterCalls { get; private set; }
        public int Counted { get { GetterCalls++; return 1; } }
        public int Broken => throw new InvalidOperationException("boom");
        public ReadFieldsMode Mode => ReadFieldsMode.Second;
        public override int Level { set => _secret = value; }
        public ref int Shared => ref _secret;
        public int this[int index] => index;
    }

    public abstract class ReadFieldsFixtureBase : MonoBehaviour
    {
        private int _baseSecret = 5;

        public virtual int Level { get => _baseSecret; set => _baseSecret = value; }
    }

    public enum ReadFieldsMode { First, Second }

    public class ReadFieldsPayload
    {
        public int count = 3;
    }
}
