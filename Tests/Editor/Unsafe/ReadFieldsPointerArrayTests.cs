// Arrays of pointers: Mono hands out an address as an object for an item, and touching that ends the Editor.
using System;
using System.Collections;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMCP.Editor.Tests
{
    public class ReadFieldsPointerArrayTests
    {
        private GameObject _target;

        [SetUp]
        public void CreateTarget()
        {
            _target = new GameObject("nexus-read-pointer-array");
            _target.AddComponent<PointerArrayFixture>();
        }

        [TearDown]
        public void DestroyTarget() => Object.DestroyImmediate(_target);

        // Without the check most of these end Unity itself, so each has a name to run it alone.
        [TestCase("Live", TestName = "PointerArray_Property")]
        [TestCase("live", TestName = "PointerArray_Field")]
        [TestCase("Grid", TestName = "PointerArray_TwoDimensions")]
        [TestCase("Jagged", TestName = "PointerArray_Jagged")]
        [TestCase("asObject", TestName = "PointerArray_FieldOfTypeObject")]
        [TestCase("AsArray", TestName = "PointerArray_PropertyOfTypeArray")]
        [TestCase("holder.live", TestName = "PointerArray_InAStruct")]
        [TestCase("adapter", TestName = "PointerArray_ArrayListAdapter")]
        [TestCase("readOnlyAdapter", TestName = "PointerArray_ReadOnlyArrayList")]
        [TestCase("started.Current", "started", TestName = "PointerArray_Enumerator")]
        [TestCase("startedAdapter.Current", "startedAdapter", TestName = "PointerArray_EnumeratorOfAnAdapter")]
        [TestCase("own", TestName = "PointerArray_OwnListClass")]
        [TestCase("live.Length", "live", TestName = "PointerArray_Length")]
        [TestCase("Numbers", TestName = "PointerArray_DataPointers")]
        [TestCase("number", TestName = "Pointer_Field")]
        public void IsRefusedBeforeItIsTouched(string name, string refused = null)
        {
            JObject answer = Read(name);
            JToken note = answer["$notes"]?[name];
            Assert.AreEqual("getter_failed", (string)note?["code"], answer.ToString());
            StringAssert.StartsWith($"The getter of '{refused ?? name}' threw NotSupportedException: Reflection cannot read a value of the type ", (string)note["message"]);
        }

        // What only holds such arrays, or structs with a function pointer, is not followed.
        [TestCase("byName", "not_a_value")]
        [TestCase("byName.Values", "not_a_value")]
        [TestCase("inObjects", "not_a_value")]
        [TestCase("holder", "not_a_value")]
        [TestCase("holders", "not_a_value")]
        [TestCase("holder.single", "getter_failed")]
        public void WhatHoldsThem_GivesANote(string name, string code)
        {
            JObject answer = Read(name);
            Assert.AreEqual(code, (string)answer["$notes"]?[name]?["code"], answer.ToString());
        }

        [TestCase("numbers", "[1,2]")]
        [TestCase("numbers.Count", "2")]
        [TestCase("oldList", "[1,\"two\"]")]
        [TestCase("oldListStarted.Current", "1")]
        public void OrdinaryListsAndEnumerators_AreStillRead(string name, string value) =>
            Assert.AreEqual(value, Read(name)[name]?.ToString(Newtonsoft.Json.Formatting.None));

        private JObject Read(string name)
        {
            var parameters = new JObject { ["instance_id"] = _target.GetRawId(), ["component_name"] = nameof(PointerArrayFixture), ["fields"] = new JArray(name, "Plain") };
            var request = new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "component_values", ["params"] = parameters };
            JObject answer = JObject.Parse(MCPServerMethods.ProcessJsonRpc(request.ToString()));
            Assert.AreEqual(3, (int?)answer["result"]?["Plain"], answer.ToString());
            return (JObject)answer["result"];
        }
    }

    [AddComponentMenu("")]
    public unsafe class PointerArrayFixture : MonoBehaviour
    {
        [NonSerialized] public delegate*<int, int>[] live = Make();
        [NonSerialized] public object asObject = Make();
        [NonSerialized] public PointerArrayHolder holder = new PointerArrayHolder { live = Make(), single = &Same };
        [NonSerialized] public PointerArrayHolder[] holders = { new PointerArrayHolder { live = Make(), single = &Same } };
        [NonSerialized] public IList adapter = ArrayList.Adapter(Make());
        [NonSerialized] public IList readOnlyAdapter = ArrayList.ReadOnly((IList)Make());
        [NonSerialized] public IEnumerator started = Started(Make());
        [NonSerialized] public IEnumerator startedAdapter = Started(ArrayList.Adapter(Make()));
        [NonSerialized] public PointerList own = new PointerList();
        [NonSerialized] public Dictionary<string, delegate*<int, int>[]> byName = new Dictionary<string, delegate*<int, int>[]> { ["a"] = Make() };
        [NonSerialized] public object[] inObjects = { Make() };
        [NonSerialized] public int* number;
        [NonSerialized] public List<int> numbers = new List<int> { 1, 2 };
        [NonSerialized] public ArrayList oldList = new ArrayList { 1, "two" };
        [NonSerialized] public IEnumerator oldListStarted = Started(new ArrayList { 1, "two" });

        public int Plain => Same(3);
        public delegate*<int, int>[] Live => Make();
        public Array AsArray => Make();
        public delegate*<int, int>[,] Grid { get { var grid = new delegate*<int, int>[1, 1]; grid[0, 0] = &Same; return grid; } }
        // Mono cannot put an item into this one: it throws ArrayTypeMismatchException.
        public delegate*<int, int>[][] Jagged => new delegate*<int, int>[2][];
        public int*[] Numbers => new[] { (int*)16 };

        internal static delegate*<int, int>[] Make() => new delegate*<int, int>[] { &Same };
        private static int Same(int value) => value;

        // Goes to the first item without asking for it.
        private static IEnumerator Started(IEnumerable items)
        {
            IEnumerator enumerator = items.GetEnumerator();
            enumerator.MoveNext();
            return enumerator;
        }
    }

    public unsafe struct PointerArrayHolder
    {
        public delegate*<int, int>[] live;
        public delegate*<int, int> single;
    }

    public unsafe class PointerList : CollectionBase, IEnumerable
    {
        private readonly delegate*<int, int>[] _items = PointerArrayFixture.Make();

        IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    }
}
