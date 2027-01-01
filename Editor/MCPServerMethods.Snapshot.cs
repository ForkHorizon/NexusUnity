using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    public static partial class MCPServerMethods
    {
        /// <summary>Default node cap for dump_scene_graph / compact_scene_snapshot; max_nodes 0 disables it.</summary>
        internal const int DefaultSnapshotMaxNodes = 200;

        // ponytail: one shared counter, depth-first; a fair per-branch budget can come with nexus_snapshot.
        internal sealed class SnapshotWalk
        {
            internal int MaxDepth = 5;
            internal bool IncludeAllProperties;
            internal bool Compact;
            internal int Remaining = int.MaxValue;
            internal int Count;
            internal bool Truncated;
            internal readonly AnswerBudget Budget = new AnswerBudget();

            internal SnapshotWalk WithMaxNodes(int maxNodes)
            {
                Remaining = maxNodes > 0 ? maxNodes : int.MaxValue;
                return this;
            }

            internal bool Take()
            {
                if (Remaining <= 0) { Truncated = true; return false; }
                Remaining--;
                Count++;
                return true;
            }
        }

        private static void RegisterSnapshotMethods()
        {
            _methods["dump_scene_graph"] = DumpSceneGraph;
            _methods["compact_scene_snapshot"] = CompactSceneSnapshot;
            _methods["get_scene_dependencies"] = GetSceneDependencies;
        }

        private static JToken CompactSceneSnapshot(JToken p)
        {
            var jo = p?.DeepClone() as JObject ?? new JObject();
            jo["compact"] = true;
            return DumpSceneGraph(jo);
        }

        internal static JToken DumpSceneGraph(JToken p)
        {
            var rootId = ExtractId(p, "root_id");
            var walk = new SnapshotWalk
            {
                MaxDepth = p?["max_depth"]?.Value<int>() ?? 5,
                IncludeAllProperties = p?["include_all_properties"]?.Value<bool>() ?? false,
                Compact = p?["compact"]?.Value<bool>() ?? false
            }.WithMaxNodes(p?["max_nodes"]?.Value<int>() ?? DefaultSnapshotMaxNodes);

            JArray roots = new JArray();
            if (rootId != default)
            {
                var rootGo = IdToObject(rootId) as GameObject;
                if (rootGo != null && walk.Take())
                {
                    roots.Add(SerializeSceneNode(rootGo, 0, walk));
                }
            }
            else
            {
                var activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();

                // Use ListPool to avoid GC allocation from array creation
                using (UnityEngine.Pool.ListPool<GameObject>.Get(out var rootGOs))
                {
                    activeScene.GetRootGameObjects(rootGOs);
                    foreach (var go in rootGOs)
                    {
                        if (!walk.Take()) break;
                        roots.Add(SerializeSceneNode(go, 0, walk));
                    }
                }
            }

            var result = new JObject
            {
                ["status"] = "Success",
                ["scene_name"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                ["hierarchy"] = roots,
                ["node_count"] = walk.Count,
                ["truncated"] = walk.Truncated
            };
            if (walk.Truncated)
            {
                result["hint"] = "Node limit reached. Pass root_id, a smaller max_depth, compact=true, or a larger max_nodes (0 = no limit).";
            }

            return result;
        }

        internal static JObject SerializeSceneNode(GameObject go, int currentDepth, SnapshotWalk walk)
        {
            JObject node = new JObject
            {
                ["name"] = go.name,
                ["instance_id"] = go.GetRawId()
            };

            if (walk.Compact)
            {
                node["components"] = SerializeComponentNames(go);
            }
            else
            {
                node["active"] = go.activeSelf;
                node["tag"] = go.tag;
                node["layer"] = LayerMask.LayerToName(go.layer);
                node["components"] = SerializeComponentSnapshots(go, walk);
            }

            if (currentDepth < walk.MaxDepth)
            {
                JArray children = new JArray();
                foreach (Transform child in go.transform)
                {
                    if (!walk.Take()) break;
                    children.Add(SerializeSceneNode(child.gameObject, currentDepth + 1, walk));
                }
                if (children.Count > 0) node["children"] = children;
            }

            return node;
        }

        private static JArray SerializeComponentNames(GameObject go)
        {
            JArray components = new JArray();
            using (UnityEngine.Pool.ListPool<Component>.Get(out var comps))
            {
                go.GetComponents(comps);
                foreach (var comp in comps)
                {
                    if (comp != null) components.Add(GetTypeName(comp.GetType()));
                }
            }
            return components;
        }

        private static JArray SerializeComponentSnapshots(GameObject go, SnapshotWalk walk)
        {
            JArray componentNodes = new JArray();
            using (UnityEngine.Pool.ListPool<Component>.Get(out var comps))
            {
                go.GetComponents(comps);
                foreach (var comp in comps)
                {
                    if (comp != null) componentNodes.Add(SerializeComponentSnapshot(comp, walk.IncludeAllProperties, walk.Budget));
                }
            }
            return componentNodes;
        }

        private static JObject SerializeComponentSnapshot(Component comp, bool includeAllProperties, AnswerBudget budget = null)
        {
            var type = comp.GetType();
            JObject obj = new JObject
            {
                ["type"] = GetTypeName(type),
                ["instance_id"] = comp.GetRawId()
            };

            if (comp is Behaviour b) obj["enabled"] = b.enabled;

            if (includeAllProperties)
            {
                budget ??= new AnswerBudget();
                var so = new SerializedObject(comp);
                var prop = so.GetIterator();
                bool enterChildren = true;
                while (prop.Next(enterChildren))
                {
                    enterChildren = false;
                    obj[prop.name] = SerializeField(prop, false, budget);
                }
            }
            else
            {
                obj["properties"] = GetKeyProperties(comp);
            }

            return obj;
        }

        private static JObject GetKeyProperties(Component comp)
        {
            JObject props = new JObject();
            if (comp is Transform t)
            {
                props["position"] = SerializeVector3(t.localPosition);
                props["rotation"] = SerializeVector3(t.localEulerAngles);
                props["scale"] = SerializeVector3(t.localScale);
            }
            else if (comp is Camera cam)
            {
                props["fov"] = cam.fieldOfView;
                props["orthographic"] = cam.orthographic;
                props["nearClip"] = cam.nearClipPlane;
                props["farClip"] = cam.farClipPlane;
            }
            else if (comp is Light l)
            {
                props["type"] = l.type.ToString();
                props["color"] = SerializeColor(l.color);
                props["intensity"] = l.intensity;
                props["range"] = l.range;
            }
            else if (comp is MeshFilter mf)
            {
                props["mesh"] = mf.sharedMesh != null ? mf.sharedMesh.name : "None";
            }
            else if (comp is MeshRenderer mr)
            {
                JArray mats = new JArray();
                foreach (var m in mr.sharedMaterials) if (m != null) mats.Add(m.name);
                props["materials"] = mats;
            }
            return props;
        }

        private static JToken GetSceneDependencies(JToken p)
        {
            var allGOs = Resources.FindObjectsOfTypeAll<GameObject>()
                .Where(go => go.hideFlags == HideFlags.None || go.hideFlags == HideFlags.NotEditable);

            var sceneRefs = new JArray();
            var activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();

            using (UnityEngine.Pool.ListPool<Component>.Get(out var components))
            {
                foreach (var go in allGOs)
                {
                    if (go.scene != activeScene) continue;

                    go.GetComponents(components);
                    foreach (var comp in components)
                    {
                        if (comp != null) CollectComponentReferences(go, comp, activeScene, sceneRefs);
                    }
                }
            }

            return new JObject
            {
                ["status"] = "Success",
                ["dependencies"] = sceneRefs
            };
        }

        // Walks a component's serialized object-reference fields and records any
        // that point at another object in the active scene.
        private static void CollectComponentReferences(GameObject go, Component comp, UnityEngine.SceneManagement.Scene activeScene, JArray sceneRefs)
        {
            using var so = new SerializedObject(comp);
            var prop = so.GetIterator();
            bool enterChildren = true;
            while (prop.Next(enterChildren))
            {
                enterChildren = false;
                if (prop.propertyType != SerializedPropertyType.ObjectReference) continue;

                JObject dep = BuildSceneReference(go, comp, prop.name, prop.objectReferenceValue, activeScene);
                if (dep != null) sceneRefs.Add(dep);
            }
        }

        private static JObject BuildSceneReference(GameObject go, Component comp, string field, UnityEngine.Object target, UnityEngine.SceneManagement.Scene activeScene)
        {
            if (target is GameObject targetGO && targetGO.scene == activeScene)
            {
                JObject dep = MakeReferenceHeader(go, comp, field);
                dep["to_go"] = targetGO.name;
                dep["to_id"] = targetGO.GetRawId();
                return dep;
            }

            if (target is Component targetComp && targetComp.gameObject.scene == activeScene)
            {
                JObject dep = MakeReferenceHeader(go, comp, field);
                dep["to_go"] = targetComp.gameObject.name;
                dep["to_comp"] = GetTypeName(targetComp.GetType());
                dep["to_id"] = targetComp.gameObject.GetRawId();
                return dep;
            }

            return null;
        }

        private static JObject MakeReferenceHeader(GameObject go, Component comp, string field)
        {
            return new JObject
            {
                ["from_go"] = go.name,
                ["from_id"] = go.GetRawId(),
                ["component"] = GetTypeName(comp.GetType()),
                ["field"] = field
            };
        }
    }
}