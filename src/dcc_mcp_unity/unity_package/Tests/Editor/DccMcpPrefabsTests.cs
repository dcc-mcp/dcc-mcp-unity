using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DccMcp.Unity.Tests
{
    public sealed class DccMcpPrefabsTests
    {
        private string Folder;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var folderGuid = AssetDatabase.CreateFolder("Assets", "DccMcpPrefabsProbe_" + Guid.NewGuid().ToString("N"));
            Folder = AssetDatabase.GUIDToAssetPath(folderGuid);
            Assert.IsNotEmpty(Folder);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            if (!string.IsNullOrEmpty(Folder))
            {
                AssetDatabase.DeleteAsset(Folder);
            }
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        }

        [Test]
        public void SavePrefabCreatesFoldersConnectsAndRefusesOverwriteByDefault()
        {
            var go = new GameObject("AuthoredProp");
            go.AddComponent<Canvas>();
            var id = DccMcpObjectIdentity.GetId(go);
            var path = Folder + "/Nested/AuthoredProp.prefab";

            var saved = DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = id,
                ["asset_path"] = path,
                ["connect"] = true,
            });

            Assert.AreEqual(path, (string)saved["asset_path"]);
            Assert.IsNotEmpty((string)saved["asset_guid"]);
            Assert.IsTrue((bool)saved["connected"]);
            Assert.IsFalse((bool)saved["overwrote"]);
            Assert.IsTrue((bool)saved["is_prefab_instance"]);
            Assert.AreEqual("Connected", (string)saved["prefab_instance_status"]);
            Assert.IsTrue((bool)saved["is_outermost_root"]);
            Assert.IsTrue(File.Exists(path));

            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = (string)saved["instance_id"],
                ["asset_path"] = path,
                ["overwrite"] = false,
            }));

            var overwritten = DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = (string)saved["instance_id"],
                ["asset_path"] = path,
                ["connect"] = false,
                ["overwrite"] = true,
            });

            Assert.IsTrue((bool)overwritten["overwrote"]);
            Assert.IsFalse((bool)overwritten["connected"]);
            Assert.AreEqual((string)saved["asset_guid"], (string)overwritten["asset_guid"]);
        }

        [Test]
        public void SavePrefabRejectsInvalidPathsAndNonSceneAssets()
        {
            var go = new GameObject("Target");
            var id = DccMcpObjectIdentity.GetId(go);

            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = id,
                ["asset_path"] = "Assets/../Escape.prefab",
            }));
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = id,
                ["asset_path"] = "Packages/com.dcc-mcp.unity/Test.prefab",
            }));
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = id,
                ["asset_path"] = Folder + "/NotAPrefab.asset",
            }));
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = id,
                ["asset_path"] = Folder + "\\Backslash.prefab",
            }));

            var assetPath = Folder + "/Persistent.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(go, assetPath);
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = DccMcpObjectIdentity.GetId(asset),
            }));

            var child = new GameObject("Child");
            child.transform.SetParent(go.transform, false);
            var parentAsset = PrefabUtility.SaveAsPrefabAsset(go, Folder + "/WithChild.prefab");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(parentAsset);
            var instanceChildId = DccMcpObjectIdentity.GetId(instance.transform.GetChild(0).gameObject);
            var missingFolder = Folder + "/ShouldNotExist";
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = instanceChildId,
                ["asset_path"] = missingFolder + "/Child.prefab",
                ["connect"] = true,
            }));
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.save", new JObject
            {
                ["instance_id"] = instanceChildId,
                ["asset_path"] = missingFolder + "/Child.prefab",
                ["connect"] = false,
            }));
            Assert.IsFalse(AssetDatabase.IsValidFolder(missingFolder));
        }

        [Test]
        public void InspectApplyAndRevertOverridesRoundTripWithFingerprintGuard()
        {
            var source = new GameObject("OverrideTarget");
            var sourceCanvas = source.AddComponent<Canvas>();
            sourceCanvas.sortingOrder = 1;
            var path = Folder + "/OverrideTarget.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(source, path);
            UnityEngine.Object.DestroyImmediate(source);

            var regular = new GameObject("NotPrefab");
            var regularInfo = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = DccMcpObjectIdentity.GetId(regular),
            });
            Assert.IsFalse((bool)regularInfo["is_prefab_instance"]);
            Assert.AreEqual("NotAPrefab", (string)regularInfo["prefab_instance_status"]);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            var instanceId = DccMcpObjectIdentity.GetId(instance);
            var canvas = instance.GetComponent<Canvas>();
            canvas.sortingOrder = 9;
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvas);
            instance.AddComponent<CanvasRenderer>();
            var child = new GameObject("AddedChild");
            child.transform.SetParent(instance.transform, false);

            var inspected = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            Assert.IsTrue((bool)inspected["is_prefab_instance"]);
            Assert.AreEqual("Connected", (string)inspected["prefab_instance_status"]);
            Assert.IsTrue((bool)inspected["is_outermost_root"]);
            Assert.AreEqual(path, (string)inspected["prefab_asset_path"]);
            Assert.IsNotEmpty((string)inspected["prefab_asset_guid"]);
            Assert.GreaterOrEqual((int)inspected["override_counts"]["modified_properties"], 1);
            Assert.AreEqual(1, (int)inspected["override_counts"]["added_components"]);
            Assert.AreEqual(1, (int)inspected["override_counts"]["added_game_objects"]);

            var fingerprint = (string)inspected["override_fingerprint"];
            Assert.AreEqual(64, fingerprint.Length);

            // Editing an added child transform or added component value must invalidate the fingerprint.
            child.transform.localPosition = new Vector3(1f, 2f, 3f);
            var afterChildMove = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            Assert.AreNotEqual(fingerprint, (string)afterChildMove["override_fingerprint"]);

            var addedCanvas = child.AddComponent<Canvas>();
            Assert.IsNotNull(addedCanvas);
            addedCanvas.overrideSorting = true;
            var addedCanvasSo = new SerializedObject(addedCanvas);
            addedCanvasSo.FindProperty("m_SortingOrder").intValue = 4;
            addedCanvasSo.ApplyModifiedPropertiesWithoutUndo();
            var afterChildComponent = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            addedCanvasSo.Update();
            addedCanvasSo.FindProperty("m_SortingOrder").intValue = 5;
            addedCanvasSo.ApplyModifiedPropertiesWithoutUndo();
            var afterAddedValueChange = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            Assert.AreNotEqual(
                (string)afterChildComponent["override_fingerprint"],
                (string)afterAddedValueChange["override_fingerprint"]);

            var childInspected = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = DccMcpObjectIdentity.GetId(child),
            });
            Assert.IsFalse((bool)childInspected["is_outermost_root"]);

            // Missing and stale fingerprints must fail closed without mutating the asset.
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.apply_overrides", new JObject
            {
                ["instance_id"] = instanceId,
            }));
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.apply_overrides", new JObject
            {
                ["instance_id"] = instanceId,
                ["expected_fingerprint"] = fingerprint,
            }));
            Assert.AreEqual(1, asset.GetComponent<Canvas>().sortingOrder);

            // Revert restores the instance back to source values and supports Undo.
            var reverted = DccMcpCommands.Execute("prefabs.revert_overrides", new JObject
            {
                ["instance_id"] = instanceId,
            });
            Assert.IsTrue((bool)reverted["reverted"]);
            Assert.AreEqual(1, instance.GetComponent<Canvas>().sortingOrder);
            Assert.IsNull(instance.GetComponent<CanvasRenderer>());
            Assert.AreEqual(0, (int)reverted["remaining_override_counts"]["added_components"]);
            Assert.AreEqual(0, (int)reverted["remaining_override_counts"]["added_game_objects"]);

            Undo.PerformUndo();
            Assert.AreEqual(9, instance.GetComponent<Canvas>().sortingOrder);
            DccMcpCommands.Execute("prefabs.revert_overrides", new JObject
            {
                ["instance_id"] = instanceId,
            });
            Assert.AreEqual(1, instance.GetComponent<Canvas>().sortingOrder);

            // Modify again and apply with matching fingerprint.
            instance.GetComponent<Canvas>().sortingOrder = 15;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance.GetComponent<Canvas>());
            var beforeApply = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            var applied = DccMcpCommands.Execute("prefabs.apply_overrides", new JObject
            {
                ["instance_id"] = instanceId,
                ["expected_fingerprint"] = beforeApply["override_fingerprint"],
            });
            Assert.IsTrue((bool)applied["applied"]);
            Assert.AreEqual(15, asset.GetComponent<Canvas>().sortingOrder);
            Assert.AreEqual(
                (int)applied["remaining_override_counts"]["total"],
                (int)applied["remaining_overrides"]);
        }

        [Test]
        public void AddedComponentValueChangeInvalidatesFingerprint()
        {
            var source = new GameObject("AddedComponentTarget", typeof(RectTransform));
            var path = Folder + "/AddedComponentTarget.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(source, path);
            UnityEngine.Object.DestroyImmediate(source);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            var instanceId = DccMcpObjectIdentity.GetId(instance);
            var added = instance.AddComponent<Canvas>();
            Assert.IsNotNull(added);
            added.overrideSorting = true;
            added.sortingOrder = 2;

            var first = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });
            added.sortingOrder = 7;
            var second = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });

            Assert.AreNotEqual(
                (string)first["override_fingerprint"],
                (string)second["override_fingerprint"]);
            Assert.Throws<InvalidOperationException>(() => DccMcpCommands.Execute("prefabs.apply_overrides", new JObject
            {
                ["instance_id"] = instanceId,
                ["expected_fingerprint"] = first["override_fingerprint"],
            }));
            Assert.IsNull(asset.GetComponent<Canvas>());
        }

#if UNITY_2022_2_OR_NEWER
        [Test]
        public void RemovedGameObjectIsReportedAndChangesFingerprint()
        {
            var source = new GameObject("RemovedChildTarget");
            var sourceChild = new GameObject("Child");
            sourceChild.transform.SetParent(source.transform, false);
            var path = Folder + "/RemovedChildTarget.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(source, path);
            UnityEngine.Object.DestroyImmediate(source);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            var instanceId = DccMcpObjectIdentity.GetId(instance);
            var before = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });

            Undo.DestroyObjectImmediate(instance.transform.GetChild(0).gameObject);
            var after = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = instanceId,
            });

            Assert.AreEqual(1, (int)after["override_counts"]["removed_game_objects"]);
            Assert.AreEqual(1, ((JArray)after["removed_game_objects"]).Count);
            Assert.AreNotEqual(
                (string)before["override_fingerprint"],
                (string)after["override_fingerprint"]);
        }
#endif

        [Test]
        public void InspectRespectsMaxOverridesTruncationWithoutLosingCounts()
        {
            var source = new GameObject("TruncateTarget", typeof(RectTransform));
            var path = Folder + "/TruncateTarget.prefab";
            var asset = PrefabUtility.SaveAsPrefabAsset(source, path);
            UnityEngine.Object.DestroyImmediate(source);

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
            instance.AddComponent<Canvas>();
            instance.AddComponent<CanvasRenderer>();
            var id = DccMcpObjectIdentity.GetId(instance);

            var bounded = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = id,
                ["max_overrides"] = 1,
            });
            Assert.IsTrue((bool)bounded["truncated"]);
            Assert.GreaterOrEqual((int)bounded["total_overrides"], 2);

            var full = DccMcpCommands.Execute("prefabs.inspect_instance", new JObject
            {
                ["instance_id"] = id,
                ["max_overrides"] = 200,
            });
            Assert.AreEqual((string)full["override_fingerprint"], (string)bounded["override_fingerprint"]);
        }
    }
}
