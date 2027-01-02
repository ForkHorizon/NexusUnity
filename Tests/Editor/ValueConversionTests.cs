// Tests that a value which cannot be written is an error, and that the field then keeps its old value.
using System;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ValueConversionTests
    {
        private const string ClipPath = "Assets/NexusValueConversion.anim";
        private const string PrefabPath = "Assets/NexusValueConversion.prefab";
        private const string DateText = "2026-12-24T15:02:11.120Z";
        private NexusValueProbe _probe;
        private GameObject _held;

        [SetUp]
        public void SetUp()
        {
            MCPServerMethods.Init();
            _held = new GameObject("NexusHeldObject");
            _probe = ScriptableObject.CreateInstance<NexusValueProbe>();
            _probe.number = 1;
            _probe.ratio = 0.5f;
            _probe.text = "old";
            _probe.size2 = new Vector2(1, 2);
            _probe.size3 = new Vector3(1, 2, 3);
            _probe.size4 = new Vector4(1, 2, 3, 4);
            _probe.area = new Rect(1, 2, 3, 4);
            _probe.box = new Bounds(Vector3.one, Vector3.one * 2);
            _probe.tint = Color.green;
            _probe.numbers = new[] { 7, 8 };
            _probe.stage = new NexusValueProbe.Stage { stones = 2, title = "old" };
            _probe.stages = new[] { new NexusValueProbe.Stage { stones = 4, title = "first" } };
            _probe.target = _held;
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_probe);
            Object.DestroyImmediate(_held);
            AssetDatabase.DeleteAsset(ClipPath);
            AssetDatabase.DeleteAsset(PrefabPath);
            foreach (string name in new[] { "NexusLamp", "NexusBadParent", "NexusBadChild" })
                for (GameObject left = GameObject.Find(name); left != null; left = GameObject.Find(name))
                    Object.DestroyImmediate(left);
        }

        [Test]
        public void UnsupportedType_FailsWithTypeName()
        {
            StringAssert.Contains("AnimationCurve", AssertFails("curve", "{\"keys\":[]}"));
        }

        [TestCase("tint", "{\"r\":1,\"g\":0,\"b\":0,\"a\":1}")]
        [TestCase("rotation", "{\"x\":0,\"y\":1,\"z\":0,\"w\":0}")]
        [TestCase("cell", "{\"x\":3,\"y\":4}")]
        [TestCase("level", "\"VeryHigh\"")]
        public void ValueWithoutConverter_IsNeverAFalseSuccess(string field, string value)
        {
            AssertFailsOrStores(field, value, () => field switch
            {
                "tint" => _probe.tint == new Color(1, 0, 0, 1),
                "rotation" => _probe.rotation.Equals(new Quaternion(0, 1, 0, 0)),
                "cell" => _probe.cell == new Vector2Int(3, 4),
                _ => _probe.level == NexusValueProbe.Level.VeryHigh
            });
        }

        [Test]
        public void BoundsAsCenterAndSize_IsNeverAFalseSuccess()
        {
            AssertFailsOrStores("box", "{\"center\":{\"x\":1,\"y\":2,\"z\":3},\"size\":{\"x\":4,\"y\":6,\"z\":8}}",
                () => _probe.box == new Bounds(new Vector3(1, 2, 3), new Vector3(4, 6, 8)));
        }

        [TestCase("box", "{\"foo\":1}")]
        [TestCase("size2", "{\"a\":1}")]
        [TestCase("size2", "{\"X\":1}")]
        [TestCase("size3", "{}")]
        [TestCase("size4", "{\"q\":1}")]
        [TestCase("area", "{\"x\":5,\"w\":3}")]
        public void BoundsOrVectorWithoutKnownKeys_Fails(string field, string value)
        {
            StringAssert.StartsWith($"'{field}'", AssertFails(field, value));
        }

        [TestCase("number", "\"abc\"", "'number'")]
        [TestCase("ratio", "\"abc\"", "'ratio'")]
        [TestCase("flag", "\"yes\"", "'flag'")]
        [TestCase("size2", "{\"x\":\"abc\"}", "'size2'")]
        [TestCase("size3", "{\"x\":null}", "'size3'")]
        [TestCase("box", "{\"x\":\"abc\"}", "'box'")]
        [TestCase("stages", "[{\"stones\":1},{\"stones\":\"x\"}]", "'stages.Array.data[1].stones'")]
        public void KnownKeyOrElementWithoutANumber_NamesThePath(string field, string value, string path)
        {
            StringAssert.StartsWith(path, AssertFails(field, value));
        }

        [Test]
        public void LongValue_IsShortenedInTheError()
        {
            string error = AssertFails("number", $"\"{new string('a', 100)}\"");
            StringAssert.Contains(new string('a', 56) + "...", error);
            StringAssert.DoesNotContain(new string('a', 57), error);
        }

        [TestCase("\"Nope\"")]
        [TestCase("null")]
        [TestCase("2.5")]
        public void EnumUnknownName_FailsAndListsValidNames(string value)
        {
            string error = AssertFails("level", value);
            StringAssert.Contains("Low", error);
            StringAssert.Contains("Mid", error);
        }

        [TestCase("512")]
        [TestCase("5000000000")]
        public void EnumNumberOutsideTheList_Fails(string value)
        {
            StringAssert.StartsWith("'level'", AssertFails("level", value));
        }

        [Test]
        public void ColourThatDoesNotParse_Fails()
        {
            Light light = _held.AddComponent<Light>();
            Color before = light.color;
            JObject answer = UpdateLight("\"properties\":{\"m_Color\":\"notacolour\"}");
            Assert.AreEqual("Failed", (string)answer["status"]);
            AssertOnlyError(answer, "m_Color");
            Assert.AreEqual(before, light.color);
        }

        [Test]
        public void NonArrayForArray_Fails()
        {
            StringAssert.StartsWith("'numbers'", AssertFails("numbers", "5"));
        }

        [Test]
        public void ArrayWithOneBadElement_KeepsOldArray()
        {
            StringAssert.Contains("data[1]", AssertFails("numbers", "[1,\"abc\",3,4]"));
            CollectionAssert.AreEqual(new[] { 7, 8 }, _probe.numbers);
        }

        [Test]
        public void UnknownNestedKey_Fails()
        {
            string error = AssertFails("stage", "{\"stones\":5,\"colour\":1}");
            StringAssert.Contains("colour", error);
            StringAssert.Contains("stones", error);
        }

        [TestCase("5")]
        [TestCase("null")]
        [TestCase("{}")]
        public void NestedObjectFromAnotherShape_Fails(string value)
        {
            string error = AssertFails("stage", value);
            StringAssert.StartsWith("'stage'", error);
            StringAssert.Contains("stones", error);
            StringAssert.Contains("title", error);
        }

        [Test]
        public void BadProperty_NeverDisturbsTheOthers()
        {
            JObject answer = Update("{\"number\":5,\"numbers\":[1,\"abc\"],\"ratio\":1.5}");
            int updated = (int)answer["updated_count"];
            Assert.IsTrue(updated == 2 || updated == 0, answer.ToString(Formatting.None));
            Assert.IsTrue(answer["errors"].Any(e => (string)e["field"] == "numbers"));
            CollectionAssert.AreEqual(new[] { 7, 8 }, _probe.numbers);
            Assert.AreEqual(updated == 2 ? 5 : 1, _probe.number);
            Assert.AreEqual(updated == 2 ? 1.5f : 0.5f, _probe.ratio);
        }

        [TestCase("{0}")]
        [TestCase("{{\"instance_id\":{0}}}")]
        public void StaleObjectId_FailsAndKeepsOldReference(string form)
        {
            AssertFails("target", string.Format(CultureInfo.InvariantCulture, form, DestroyedId()));
            Assert.AreSame(_held, _probe.target);
        }

        [TestCase("\"Assets/NexusNoSuchFile.prefab\"", "no asset at")]
        [TestCase("\"\"", "no asset at")]
        [TestCase("{\"instance_id\":\"abc\"}", "no object has the instance_id")]
        public void ReferenceThatNamesNothing_FailsAndKeepsOldReference(string value, string part)
        {
            StringAssert.Contains(part, AssertFails("target", value));
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void ReferenceAsNumberText_FailsAndKeepsOldReference()
        {
            AssertFails("target", $"\"{DestroyedId()}\"");
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void ObjectOfWrongTypeById_FailsAndKeepsOldReference()
        {
            string error = AssertFails("target", CreateClip().GetRawId().ToString(CultureInfo.InvariantCulture));
            StringAssert.Contains("AnimationClip", error);
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void GuidAndFileIdOfWrongType_FailsAndKeepsOldReference()
        {
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(CreateClip(), out string guid, out long fileId);
            AssertFails("target", $"{{\"guid\":\"{guid}\",\"file_id\":{fileId}}}");
            StringAssert.Contains("file_id", AssertFails("target", $"{{\"guid\":\"{guid}\",\"file_id\":\"abc\"}}"));
            StringAssert.Contains("file_id", AssertFails("target", $"{{\"guid\":\"{guid}\",\"file_id\":1.5}}"));
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void MissingGuid_Fails()
        {
            AssertFails("target", "{\"guid\":\"0123456789abcdef0123456789abcdef\",\"file_id\":1}");
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void MissingFileId_Fails()
        {
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(CreateClip(), out string guid, out long _);
            AssertFails("target", $"{{\"guid\":\"{guid}\",\"file_id\":1}}");
            Assert.AreSame(_held, _probe.target);
        }

        [Test]
        public void SpriteByPathThatDoesNotFit_Fails()
        {
            CreateClip();
            var texture = new Texture2D(2, 2);
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 2, 2), Vector2.zero);
            try
            {
                _probe.icon = sprite;
                string error = AssertFails("icon", $"\"{ClipPath}\"");
                StringAssert.Contains("Sprite", error);
                StringAssert.Contains("AnimationClip", error);
                Assert.AreSame(sprite, _probe.icon);
            }
            finally
            {
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void NullAndZero_StillClearTheReference()
        {
            string id = _held.GetRawId().ToString(CultureInfo.InvariantCulture);
            foreach (string clear in new[] { "null", "0", "{\"instance_id\":0}", "{\"instance_id\":\"0\"}" })
            {
                AssertAllWritten(Update($"{{\"target\":{clear}}}"), 1);
                Assert.IsTrue(_probe.target == null, clear);
                AssertAllWritten(Update($"{{\"target\":{{\"instance_id\":\"{id}\",\"name\":\"x\",\"type\":\"GameObject\"}}}}"), 1);
                Assert.AreSame(_held, _probe.target);
            }
        }

        [TestCase("{}")]
        [TestCase("true")]
        [TestCase("[1]")]
        [TestCase("1.5")]
        [TestCase("{\"guid\":\"00000000000000000000000000000000\"}")]
        [TestCase("{\"guid\":null,\"file_id\":1}")]
        public void ReferenceObjectWithoutAKnownForm_Fails(string value)
        {
            StringAssert.StartsWith("'target'", AssertFails("target", value));
            Assert.AreSame(_held, _probe.target);
        }

        [TestCase("text", "\"" + DateText + "\"")]
        [TestCase("stages", "[{\"stones\":1,\"title\":\"" + DateText + "\"}]")]
        [TestCase("text", "{\"when\":\"" + DateText + "\"}")]
        public void DateAndTimeAsText_IsNeverStoredInAnotherForm(string field, string value)
        {
            string error = AssertFailsOrStores(field, value,
                () => (field == "text" ? _probe.text : _probe.stages[0].title).Contains(DateText));
            if (error != null) StringAssert.Contains("date and time", error);
        }

        [Test]
        public void DateWithoutTime_IsStoredAsItIs()
        {
            AssertAllWritten(Update("{\"text\":\"2026-12-24\"}"), 1);
            Assert.AreEqual("2026-12-24", _probe.text);
        }

        [Test]
        public void DateAndTimeInJsonData_IsAnError()
        {
            Light light = _held.AddComponent<Light>();
            Color before = light.color;
            JObject answer = UpdateLight(
                "\"json_data\":\"{\\\"m_Color\\\":\\\"2026-12-24T15:02:11Z\\\",\\\"m_Intensity\\\":3}\"");
            Assert.AreEqual(1, answer["errors"].Count(), answer.ToString(Formatting.None));
            Assert.AreEqual("m_Color", (string)answer["errors"][0]["field"]);
            Assert.AreNotEqual(2, (int)answer["updated_count"]);
            Assert.AreEqual(before, light.color);
        }

        [Test]
        public void DecimalNumberInTextField_KeepsThePoint()
        {
            CultureInfo before = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                AssertAllWritten(Update("{\"text\":1.5}"), 1);
            }
            finally
            {
                CultureInfo.CurrentCulture = before;
            }
            Assert.AreEqual("1.5", _probe.text);
        }

        [Test]
        public void AcceptedValues_AreStillWritten()
        {
            var other = new GameObject("NexusLamp");
            JObject answer = Update("{\"number\":\"5\",\"ratio\":1.5,\"flag\":\"true\",\"text\":12,\"size2\":{\"x\":9},"
                + "\"size3\":[4,5,6],\"size4\":{\"w\":9},\"area\":{\"width\":9},\"box\":{\"x\":4,\"y\":5,\"z\":6},"
                + "\"tint\":\"#FF0000FF\",\"level\":\"Very High\",\"target\":" + other.GetRawId().ToString(CultureInfo.InvariantCulture)
                + ",\"numbers\":[1,2],\"stage\":{\"stones\":3},\"stages\":[{\"stones\":1},{\"stones\":2}],"
                + "\"stages.Array.data[1].stones\":7}");
            AssertAllWritten(answer, 16);
            Assert.AreEqual(5, _probe.number);
            Assert.AreEqual(1.5f, _probe.ratio);
            Assert.IsTrue(_probe.flag);
            Assert.AreEqual("12", _probe.text);
            Assert.AreEqual(new Vector2(9, 2), _probe.size2);
            Assert.AreEqual(new Vector3(4, 5, 6), _probe.size3);
            Assert.AreEqual(new Vector4(1, 2, 3, 9), _probe.size4);
            Assert.AreEqual(new Rect(1, 2, 9, 4), _probe.area);
            Assert.AreEqual(new Bounds(new Vector3(4, 5, 6), Vector3.one * 2), _probe.box);
            Assert.AreEqual(Color.red, _probe.tint);
            Assert.AreEqual(NexusValueProbe.Level.VeryHigh, _probe.level);
            Assert.AreSame(other, _probe.target);
            CollectionAssert.AreEqual(new[] { 1, 2 }, _probe.numbers);
            Assert.AreEqual(3, _probe.stage.stones);
            Assert.AreEqual("old", _probe.stage.title);
            CollectionAssert.AreEqual(new[] { 1, 7 }, _probe.stages.Select(s => s.stones));
        }

        [Test]
        public void NestedObjectInsideAReferenceCircle_IsWrittenCompletely()
        {
            var probe = ScriptableObject.CreateInstance<LoopProbe>();
            try
            {
                probe.loop = new Loop { body = new Body() };
                probe.loop.body.back = probe.loop;
                JObject answer = (JObject)Call("update_scriptable_object",
                    ParamsFor(probe, "{\"loop.body.back.body\":{\"x\":5,\"y\":6}}"))["result"];
                AssertAllWritten(answer, 1);
                Assert.AreEqual(5, probe.loop.body.x);
                Assert.AreEqual(6, probe.loop.body.y);
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
        }

        [Test]
        public void SubclassOfTheFieldType_IsAssigned()
        {
            var probe = ScriptableObject.CreateInstance<LoopProbe>();
            try
            {
                var place = _held.AddComponent<RectTransform>();
                Light light = _held.AddComponent<Light>();
                JObject answer = (JObject)Call("update_scriptable_object",
                    ParamsFor(probe, $"{{\"place\":{place.GetRawId()},\"part\":{light.GetRawId()}}}"))["result"];
                AssertAllWritten(answer, 2);
                Assert.AreSame(place, probe.place);
                Assert.AreSame(light, probe.part);
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
        }

        [TestCase("{0}")]
        [TestCase("{{\"instance_id\":{0}}}")]
        public void GameObjectOnAComponentField_AssignsItsComponent(string form)
        {
            var other = new GameObject("NexusLamp", typeof(Rigidbody));
            HingeJoint joint = _held.AddComponent<HingeJoint>();
            AssertAllWritten(UpdateBody(string.Format(CultureInfo.InvariantCulture, form, other.GetRawId())), 1);
            Assert.AreSame(other.GetComponent<Rigidbody>(), joint.connectedBody);
        }

        [Test]
        public void GameObjectWithoutTheComponent_FailsAndKeepsOldReference()
        {
            var other = new GameObject("NexusLamp", typeof(Rigidbody));
            HingeJoint joint = _held.AddComponent<HingeJoint>();
            joint.connectedBody = other.GetComponent<Rigidbody>();
            var bare = new GameObject("NexusBadChild");
            JObject answer = UpdateBody(bare.GetRawId().ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("Failed", (string)answer["status"]);
            AssertOnlyError(answer, "m_ConnectedBody");
            Assert.AreSame(other.GetComponent<Rigidbody>(), joint.connectedBody);
        }

        [Test]
        public void PrefabByPathAndComponentByGuid_AreAssigned()
        {
            HingeJoint joint = _held.AddComponent<HingeJoint>();
            Rigidbody body = PrefabUtility.SaveAsPrefabAsset(new GameObject("NexusLamp", typeof(Rigidbody)), PrefabPath).GetComponent<Rigidbody>();
            AssertAllWritten(UpdateBody($"\"{PrefabPath}\""), 1);
            Assert.AreEqual(body, joint.connectedBody);

            joint.connectedBody = null;
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(body, out string guid, out long fileId);
            AssertAllWritten(UpdateBody($"{{\"guid\":\"{guid}\",\"file_id\":\"{fileId}\"}}"), 1);
            Assert.AreEqual(body, joint.connectedBody);
        }

        [Test]
        public void CreateHierarchy_ValueThatCannotBeWritten_IsNeverASilentSuccess()
        {
            JObject response = Call("create_hierarchy", "{\"tree\":{\"name\":\"NexusLamp\",\"components\":[\"Light\"],"
                + "\"properties\":{\"Light\":{\"m_Color\":\"notacolour\",\"m_Intensity\":2}}}}");
            if (response["error"] == null)
            {
                Assert.AreNotEqual("Success", (string)response["result"]["status"]);
                Assert.AreEqual("m_Color", (string)response["result"]["errors"][0]["field"]);
            }
            GameObject lamp = GameObject.Find("NexusLamp");
            if (lamp != null) Assert.AreEqual(2f, lamp.GetComponent<Light>().intensity);
        }

        [Test]
        public void CreateHierarchy_BadValuesInParentAndChild_AreBothReported()
        {
            JObject response = Call("create_hierarchy", "{\"tree\":{\"name\":\"NexusBadParent\",\"components\":[\"Light\"],"
                + "\"properties\":{\"Light\":{\"m_Color\":\"notacolour\"}},\"children\":[{\"name\":\"NexusBadChild\","
                + "\"components\":[\"Light\"],\"properties\":{\"Light\":{\"m_Intensity\":\"abc\"}}}]}}");
            Assert.IsNotNull(response["result"], response.ToString(Formatting.None));
            Assert.AreNotEqual("Success", (string)response["result"]["status"]);
            CollectionAssert.AreEqual(new[] { "NexusBadParent/Light/m_Color", "NexusBadChild/Light/m_Intensity" },
                response["result"]["errors"].Select(e => $"{e["object"]}/{e["component"]}/{e["field"]}"));

            GameObject parent = GameObject.Find("NexusBadParent");
            if (parent == null) Assert.IsNull(GameObject.Find("NexusBadChild"));
            else Assert.IsNotNull(parent.transform.Find("NexusBadChild").GetComponent<Light>());
        }

        /// <summary>Sends one value that must be refused, checks that nothing changed, and returns the error text.</summary>
        private string AssertFails(string field, string value)
        {
            string before = EditorJsonUtility.ToJson(_probe);
            JObject answer = Update($"{{\"{field}\":{value}}}");
            AssertOnlyError(answer, field);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(_probe));
            return (string)answer["errors"][0]["error"];
        }

        /// <summary>Like <see cref="AssertFails"/>, but the value may also be stored. Then the result is null.</summary>
        private string AssertFailsOrStores(string field, string value, Func<bool> stored)
        {
            string before = EditorJsonUtility.ToJson(_probe);
            JObject answer = Update($"{{\"{field}\":{value}}}");
            if ((int)answer["updated_count"] == 1)
            {
                AssertAllWritten(answer, 1);
                Assert.IsTrue(stored(), "Counted as updated, but the field holds another value.");
                return null;
            }
            AssertOnlyError(answer, field);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(_probe));
            return (string)answer["errors"][0]["error"];
        }

        private static void AssertOnlyError(JObject answer, string field)
        {
            Assert.AreEqual(0, (int)answer["updated_count"], answer.ToString(Formatting.None));
            Assert.AreEqual(1, answer["errors"].Count(), answer.ToString(Formatting.None));
            Assert.AreEqual(field, (string)answer["errors"][0]["field"]);
        }

        private static void AssertAllWritten(JObject answer, int count)
        {
            Assert.AreEqual(0, answer["errors"].Count(), answer.ToString(Formatting.None));
            Assert.AreEqual(count, (int)answer["updated_count"]);
        }

        private JObject Update(string properties)
        {
            JObject response = Call("update_scriptable_object", ParamsFor(_probe, properties));
            Assert.IsNotNull(response["result"], response.ToString(Formatting.None));
            return (JObject)response["result"];
        }

        private JObject UpdateLight(string data) => UpdateHeld("Light", data);

        private JObject UpdateBody(string value) => UpdateHeld("HingeJoint", $"\"properties\":{{\"m_ConnectedBody\":{value}}}");

        private JObject UpdateHeld(string component, string data)
        {
            string id = _held.GetRawId().ToString(CultureInfo.InvariantCulture);
            JObject response = Call("update_component", $"{{\"instance_id\":{id},\"component_name\":\"{component}\",{data}}}");
            Assert.IsNotNull(response["result"], response.ToString(Formatting.None));
            return (JObject)response["result"];
        }

        private static string ParamsFor(Object target, string properties)
        {
            string id = target.GetRawId().ToString(CultureInfo.InvariantCulture);
            return $"{{\"instance_id\":{id},\"properties\":{properties}}}";
        }

        private static JObject Call(string method, string parameters) => JObject.Parse(MCPServerMethods.ProcessJsonRpc(
            $"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"{method}\",\"params\":{parameters}}}"));

        private static string DestroyedId()
        {
            var gone = new GameObject("NexusGone");
            string id = gone.GetRawId().ToString(CultureInfo.InvariantCulture);
            Object.DestroyImmediate(gone);
            return id;
        }

        private static AnimationClip CreateClip()
        {
            var clip = new AnimationClip();
            AssetDatabase.CreateAsset(clip, ClipPath);
            return clip;
        }

        private sealed class LoopProbe : ScriptableObject
        {
            [SerializeReference] public Loop loop;
            public Transform place;
            public Behaviour part;
        }

        [Serializable]
        private sealed class Loop
        {
            public Body body;
        }

        [Serializable]
        private sealed class Body
        {
            [SerializeReference] public Loop back;
            public int x;
            public int y;
        }

        [Test]
        public void SpriteByTexturePath_AssignsTheSprite()
        {
            string path = ReferenceConversionTests.CreateTexture("Ring", TextureImporterType.Sprite);
            try
            {
                AssertAllWritten(Update($"{{\"icon\":\"{path}\"}}"), 1);
                Assert.IsTrue(_probe.icon != null && _probe.icon == AssetDatabase.LoadAssetAtPath<Sprite>(path));
            }
            finally { AssetDatabase.DeleteAsset(ReferenceConversionTests.Folder); }
        }

        [TestCase("\"{0}\"")]
        [TestCase("{{\"instance_id\":\"{0}\"}}")]
        public void ReferenceAsNumberText_AssignsTheObject(string form)
        {
            _probe.target = null;
            AssertAllWritten(Update($"{{\"target\":{string.Format(CultureInfo.InvariantCulture, form, _held.GetRawId())}}}"), 1);
            Assert.AreSame(_held, _probe.target);
        }
    }
}
