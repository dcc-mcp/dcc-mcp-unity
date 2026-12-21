using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DccMcp.Unity
{
    internal static class DccMcpPrefabs
    {
        private const int DefaultMaxOverrides = 200;
        private const int MaxAllowedOverrides = 500;
        private const int MaxOverrideValueCharacters = 512;
        private const int MaxAssetPathCharacters = 512;
        private const int Sha256HexLength = 64;

        internal static JObject InspectInstance(JObject parameters)
        {
            var args = parameters ?? new JObject();
            var go = RequireSceneGameObject(args, "instance_id");
            var maxOverrides = ReadOptionalBoundedInt(
                args,
                "max_overrides",
                DefaultMaxOverrides,
                1,
                MaxAllowedOverrides);
            return BuildInspection(go, maxOverrides);
        }

        internal static JObject Save(JObject parameters)
        {
            var args = parameters ?? new JObject();
            var go = RequireSceneGameObject(args, "instance_id");
            var assetPath = RequirePrefabAssetPath(args, "asset_path");
            var connect = ReadOptionalBool(args, "connect", true);
            var overwrite = ReadOptionalBool(args, "overwrite", false);

            if (PrefabUtility.IsPartOfPrefabInstance(go)
                && !PrefabUtility.IsOutermostPrefabInstanceRoot(go))
            {
                throw new InvalidOperationException(
                    "Cannot save a non-root child of an existing Prefab instance as a Prefab asset; "
                    + "target the outermost Prefab instance root.");
            }

            DccMcpJobs.EnsureProjectAssetPathSafe(assetPath);
            var fullPath = ResolveProjectFullPath(assetPath);
            var existingGuid = AssetDatabase.AssetPathToGUID(assetPath);
            var exists = File.Exists(fullPath) || !string.IsNullOrEmpty(existingGuid);
            if (exists && !overwrite)
            {
                throw new InvalidOperationException(
                    "Prefab asset already exists at " + assetPath
                    + "; set overwrite=true to replace it.");
            }

            EnsureParentFolderExists(assetPath);
            DccMcpJobs.EnsureProjectAssetPathSafe(assetPath);

            GameObject savedAsset;
            bool success;
            GameObject resultObject = go;
            if (connect)
            {
                Undo.RegisterFullObjectHierarchyUndo(go, "DCC-MCP save prefab and connect");
                savedAsset = PrefabUtility.SaveAsPrefabAssetAndConnect(
                    go,
                    assetPath,
                    InteractionMode.UserAction,
                    out success);
                if (success && savedAsset != null)
                {
                    resultObject = go;
                    EditorSceneManager.MarkSceneDirty(resultObject.scene);
                }
            }
            else
            {
                savedAsset = PrefabUtility.SaveAsPrefabAsset(go, assetPath, out success);
            }

            if (!success || savedAsset == null)
            {
                throw new InvalidOperationException(
                    "Unity failed to save prefab asset at " + assetPath + ".");
            }

            var savedGuid = AssetDatabase.AssetPathToGUID(assetPath);
            if (string.IsNullOrEmpty(savedGuid))
            {
                throw new InvalidOperationException(
                    "Saved prefab asset could not be verified in AssetDatabase: " + assetPath + ".");
            }

            return new JObject
            {
                ["asset_path"] = assetPath,
                ["asset_guid"] = savedGuid,
                ["connected"] = connect,
                ["overwrote"] = exists,
                ["instance_id"] = DccMcpObjectIdentity.GetId(resultObject),
                ["name"] = resultObject.name,
                ["is_prefab_instance"] = PrefabUtility.IsPartOfPrefabInstance(resultObject),
                ["prefab_instance_status"] = PrefabUtility.GetPrefabInstanceStatus(resultObject).ToString(),
                ["is_outermost_root"] = PrefabUtility.IsOutermostPrefabInstanceRoot(resultObject),
            };
        }

        internal static JObject ApplyOverrides(JObject parameters)
        {
            var args = parameters ?? new JObject();
            var root = RequireOutermostPrefabInstanceRoot(args, "instance_id");
            var expectedFingerprint = RequireFingerprint(args, "expected_fingerprint");

            var status = PrefabUtility.GetPrefabInstanceStatus(root);
            if (status != PrefabInstanceStatus.Connected)
            {
                throw new InvalidOperationException(
                    "Prefab instance must be Connected to apply overrides (current status: "
                    + status.ToString() + ").");
            }

            var assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            ValidateProjectPrefabAssetPath(assetPath);
            DccMcpJobs.EnsureProjectAssetPathSafe(assetPath);

            var before = BuildInspection(root, DefaultMaxOverrides);
            var actualFingerprint = (string)before["override_fingerprint"];
            if (!string.Equals(expectedFingerprint, actualFingerprint, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Prefab override fingerprint changed; call inspect_prefab_instance again before applying.");
            }

            PrefabUtility.ApplyPrefabInstance(root, InteractionMode.UserAction);
            if (root.scene.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(root.scene);
            }

            var after = BuildInspection(root, DefaultMaxOverrides);
            var remainingTotal = (int)after["total_overrides"];

            return new JObject
            {
                ["applied"] = true,
                ["instance_id"] = DccMcpObjectIdentity.GetId(root),
                ["name"] = root.name,
                ["prefab_asset_path"] = after["prefab_asset_path"],
                ["prefab_asset_guid"] = after["prefab_asset_guid"],
                ["prefab_instance_status"] = after["prefab_instance_status"],
                ["previous_fingerprint"] = actualFingerprint,
                ["override_fingerprint"] = after["override_fingerprint"],
                ["applied_override_counts"] = before["override_counts"],
                ["applied_total_overrides"] = before["total_overrides"],
                ["remaining_overrides"] = remainingTotal,
                ["remaining_override_counts"] = after["override_counts"],
                ["has_remaining_overrides"] = remainingTotal > 0,
            };
        }

        internal static JObject RevertOverrides(JObject parameters)
        {
            var args = parameters ?? new JObject();
            var root = RequireOutermostPrefabInstanceRoot(args, "instance_id");

            var status = PrefabUtility.GetPrefabInstanceStatus(root);
            if (status != PrefabInstanceStatus.Connected)
            {
                throw new InvalidOperationException(
                    "Prefab instance must be Connected to revert overrides (current status: "
                    + status.ToString() + ").");
            }

            var before = BuildInspection(root, DefaultMaxOverrides);
            PrefabUtility.RevertPrefabInstance(root, InteractionMode.UserAction);
            if (root.scene.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(root.scene);
            }

            var after = BuildInspection(root, DefaultMaxOverrides);
            var remainingTotal = (int)after["total_overrides"];

            return new JObject
            {
                ["reverted"] = true,
                ["instance_id"] = DccMcpObjectIdentity.GetId(root),
                ["name"] = root.name,
                ["prefab_asset_path"] = after["prefab_asset_path"],
                ["prefab_asset_guid"] = after["prefab_asset_guid"],
                ["prefab_instance_status"] = after["prefab_instance_status"],
                ["previous_fingerprint"] = before["override_fingerprint"],
                ["override_fingerprint"] = after["override_fingerprint"],
                ["reverted_override_counts"] = before["override_counts"],
                ["reverted_total_overrides"] = before["total_overrides"],
                ["remaining_overrides"] = remainingTotal,
                ["remaining_override_counts"] = after["override_counts"],
                ["has_remaining_overrides"] = remainingTotal > 0,
            };
        }

        internal static string ValidateProjectPrefabAssetPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath)
                || assetPath.Length > MaxAssetPathCharacters
                || assetPath.IndexOf('\\') >= 0
                || !assetPath.StartsWith("Assets/", StringComparison.Ordinal)
                || !assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "asset_path must be a forward-slash .prefab path under Assets/.");
            }

            var segments = assetPath.Split('/');
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (string.IsNullOrEmpty(segment)
                    || segment == "."
                    || segment == ".."
                    || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    throw new InvalidOperationException(
                        "asset_path contains an invalid path segment.");
                }
            }

            if (segments.Length < 2 || string.IsNullOrEmpty(Path.GetFileNameWithoutExtension(assetPath)))
            {
                throw new InvalidOperationException(
                    "asset_path must include a valid prefab filename under Assets/.");
            }

            return assetPath;
        }

        private static JObject BuildInspection(GameObject go, int maxOverrides)
        {
            var isPrefabInstance = PrefabUtility.IsPartOfPrefabInstance(go);
            var status = PrefabUtility.GetPrefabInstanceStatus(go);
            var isOutermostRoot = isPrefabInstance && PrefabUtility.IsOutermostPrefabInstanceRoot(go);
            var isVariant = isPrefabInstance && PrefabUtility.IsPartOfVariantPrefab(go);
            var outermostRoot = isPrefabInstance
                ? PrefabUtility.GetOutermostPrefabInstanceRoot(go)
                : null;
            var queryRoot = isOutermostRoot ? go : (outermostRoot != null ? outermostRoot : null);
            var assetPath = isPrefabInstance
                ? (PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go) ?? string.Empty)
                : string.Empty;
            var assetGuid = string.IsNullOrEmpty(assetPath)
                ? string.Empty
                : (AssetDatabase.AssetPathToGUID(assetPath) ?? string.Empty);

            var modifiedEntries = new List<OverrideEntry>();
            var addedComponentEntries = new List<OverrideEntry>();
            var removedComponentEntries = new List<OverrideEntry>();
            var addedGameObjectEntries = new List<OverrideEntry>();
            var removedGameObjectEntries = new List<OverrideEntry>();

            if (isPrefabInstance && queryRoot != null && status != PrefabInstanceStatus.NotAPrefab)
            {
                CollectPropertyModifications(queryRoot, modifiedEntries);
                CollectAddedComponents(queryRoot, addedComponentEntries);
                CollectRemovedComponents(queryRoot, removedComponentEntries);
                CollectAddedGameObjects(queryRoot, addedGameObjectEntries);
                CollectRemovedGameObjects(queryRoot, removedGameObjectEntries);
            }

            modifiedEntries.Sort(CompareOverrideEntries);
            addedComponentEntries.Sort(CompareOverrideEntries);
            removedComponentEntries.Sort(CompareOverrideEntries);
            addedGameObjectEntries.Sort(CompareOverrideEntries);
            removedGameObjectEntries.Sort(CompareOverrideEntries);

            var instanceId = DccMcpObjectIdentity.GetId(go);
            var statusText = status.ToString();
            var fingerprint = ComputeFingerprint(
                instanceId,
                assetPath,
                assetGuid,
                statusText,
                modifiedEntries,
                addedComponentEntries,
                removedComponentEntries,
                addedGameObjectEntries,
                removedGameObjectEntries);

            var budget = maxOverrides;
            var truncated = false;
            var modifiedItems = TakeBounded(modifiedEntries, ref budget, ref truncated);
            var addedComponentItems = TakeBounded(addedComponentEntries, ref budget, ref truncated);
            var removedComponentItems = TakeBounded(removedComponentEntries, ref budget, ref truncated);
            var addedGameObjectItems = TakeBounded(addedGameObjectEntries, ref budget, ref truncated);
            var removedGameObjectItems = TakeBounded(removedGameObjectEntries, ref budget, ref truncated);

            var totalCount = modifiedEntries.Count
                + addedComponentEntries.Count
                + removedComponentEntries.Count
                + addedGameObjectEntries.Count
                + removedGameObjectEntries.Count;

            return new JObject
            {
                ["instance_id"] = instanceId,
                ["name"] = go.name,
                ["is_prefab_instance"] = isPrefabInstance,
                ["prefab_instance_status"] = statusText,
                ["is_outermost_root"] = isOutermostRoot,
                ["is_variant"] = isVariant,
                ["outermost_root_instance_id"] = outermostRoot != null
                    ? (JToken)new JValue(DccMcpObjectIdentity.GetId(outermostRoot))
                    : JValue.CreateNull(),
                ["prefab_asset_path"] = assetPath,
                ["prefab_asset_guid"] = assetGuid,
                ["override_fingerprint"] = fingerprint,
                ["total_overrides"] = totalCount,
                ["override_counts"] = new JObject
                {
                    ["modified_properties"] = modifiedEntries.Count,
                    ["added_components"] = addedComponentEntries.Count,
                    ["removed_components"] = removedComponentEntries.Count,
                    ["added_game_objects"] = addedGameObjectEntries.Count,
                    ["removed_game_objects"] = removedGameObjectEntries.Count,
                    ["total"] = totalCount,
                },
                ["modified_properties"] = modifiedItems,
                ["added_components"] = addedComponentItems,
                ["removed_components"] = removedComponentItems,
                ["added_game_objects"] = addedGameObjectItems,
                ["removed_game_objects"] = removedGameObjectItems,
                ["truncated"] = truncated,
            };
        }

        private static void CollectPropertyModifications(
            GameObject root,
            List<OverrideEntry> entries)
        {
            var modifications = PrefabUtility.GetPropertyModifications(root);
            if (modifications == null)
            {
                return;
            }

            for (var i = 0; i < modifications.Length; i++)
            {
                var mod = modifications[i];
                if (mod == null)
                {
                    continue;
                }

                var targetId = mod.target != null ? DccMcpObjectIdentity.GetId(mod.target) : string.Empty;
                var targetType = mod.target != null ? mod.target.GetType().FullName : string.Empty;
                var targetName = mod.target != null ? mod.target.name : string.Empty;
                var propertyPath = mod.propertyPath ?? string.Empty;
                var rawValue = mod.value ?? string.Empty;
                var refId = mod.objectReference != null
                    ? DccMcpObjectIdentity.GetId(mod.objectReference)
                    : string.Empty;
                var refPath = mod.objectReference != null
                    ? (AssetDatabase.GetAssetPath(mod.objectReference) ?? string.Empty)
                    : string.Empty;

                var canonical = new JObject
                {
                    ["target_id"] = targetId,
                    ["target_type"] = targetType,
                    ["target_name"] = targetName,
                    ["property_path"] = propertyPath,
                    ["value"] = rawValue,
                    ["object_reference_id"] = refId,
                    ["object_reference_path"] = refPath,
                }.ToString(Formatting.None);

                var item = new JObject
                {
                    ["target_id"] = string.IsNullOrEmpty(targetId) ? (JToken)JValue.CreateNull() : targetId,
                    ["target_type"] = string.IsNullOrEmpty(targetType) ? (JToken)JValue.CreateNull() : targetType,
                    ["target_name"] = string.IsNullOrEmpty(targetName) ? (JToken)JValue.CreateNull() : targetName,
                    ["property_path"] = propertyPath,
                    ["value"] = Truncate(rawValue, MaxOverrideValueCharacters),
                    ["object_reference_path"] = string.IsNullOrEmpty(refPath) ? (JToken)JValue.CreateNull() : refPath,
                };

                var sortKey = targetId + "|" + targetType + "|" + propertyPath + "|" + rawValue + "|" + refId;
                entries.Add(new OverrideEntry(sortKey, canonical, item));
            }
        }

        private static void CollectAddedComponents(
            GameObject root,
            List<OverrideEntry> entries)
        {
            var added = PrefabUtility.GetAddedComponents(root);
            if (added == null)
            {
                return;
            }

            for (var i = 0; i < added.Count; i++)
            {
                var entry = added[i];
                var component = entry == null ? null : entry.instanceComponent;
                var componentId = component != null ? DccMcpObjectIdentity.GetId(component) : string.Empty;
                var componentType = component != null ? component.GetType().FullName : string.Empty;
                var owner = component != null ? component.gameObject : null;
                var ownerId = owner != null ? DccMcpObjectIdentity.GetId(owner) : string.Empty;
                var ownerName = owner != null ? owner.name : string.Empty;

                var serializedJson = component != null
                    ? EditorJsonUtility.ToJson(component)
                    : string.Empty;

                var canonical = new JObject
                {
                    ["component_id"] = componentId,
                    ["component_type"] = componentType,
                    ["game_object_id"] = ownerId,
                    ["game_object_name"] = ownerName,
                    ["serialized"] = serializedJson,
                }.ToString(Formatting.None);

                var item = new JObject
                {
                    ["component_id"] = string.IsNullOrEmpty(componentId) ? (JToken)JValue.CreateNull() : componentId,
                    ["component_type"] = string.IsNullOrEmpty(componentType) ? (JToken)JValue.CreateNull() : componentType,
                    ["game_object_id"] = string.IsNullOrEmpty(ownerId) ? (JToken)JValue.CreateNull() : ownerId,
                    ["game_object_name"] = string.IsNullOrEmpty(ownerName) ? (JToken)JValue.CreateNull() : ownerName,
                };

                entries.Add(new OverrideEntry(ownerId + "|" + componentType + "|" + componentId, canonical, item));
            }
        }

        private static void CollectRemovedComponents(
            GameObject root,
            List<OverrideEntry> entries)
        {
            var removed = PrefabUtility.GetRemovedComponents(root);
            if (removed == null)
            {
                return;
            }

            for (var i = 0; i < removed.Count; i++)
            {
                var entry = removed[i];
                var assetComponent = entry == null ? null : entry.assetComponent;
                var containingGo = entry == null ? null : entry.containingInstanceGameObject;
                var assetComponentId = assetComponent != null
                    ? DccMcpObjectIdentity.GetId(assetComponent)
                    : string.Empty;
                var componentType = assetComponent != null ? assetComponent.GetType().FullName : string.Empty;
                var containingId = containingGo != null
                    ? DccMcpObjectIdentity.GetId(containingGo)
                    : string.Empty;
                var containingName = containingGo != null ? containingGo.name : string.Empty;

                var canonical = new JObject
                {
                    ["asset_component_id"] = assetComponentId,
                    ["component_type"] = componentType,
                    ["containing_game_object_id"] = containingId,
                    ["containing_game_object_name"] = containingName,
                }.ToString(Formatting.None);

                var item = new JObject
                {
                    ["asset_component_id"] = string.IsNullOrEmpty(assetComponentId) ? (JToken)JValue.CreateNull() : assetComponentId,
                    ["component_type"] = string.IsNullOrEmpty(componentType) ? (JToken)JValue.CreateNull() : componentType,
                    ["containing_game_object_id"] = string.IsNullOrEmpty(containingId) ? (JToken)JValue.CreateNull() : containingId,
                    ["containing_game_object_name"] = string.IsNullOrEmpty(containingName) ? (JToken)JValue.CreateNull() : containingName,
                };

                entries.Add(new OverrideEntry(containingId + "|" + componentType + "|" + assetComponentId, canonical, item));
            }
        }

        private static void CollectAddedGameObjects(
            GameObject root,
            List<OverrideEntry> entries)
        {
            var added = PrefabUtility.GetAddedGameObjects(root);
            if (added == null)
            {
                return;
            }

            for (var i = 0; i < added.Count; i++)
            {
                var entry = added[i];
                var child = entry == null ? null : entry.instanceGameObject;
                var childId = child != null ? DccMcpObjectIdentity.GetId(child) : string.Empty;
                var childName = child != null ? child.name : string.Empty;
                var parentTransform = child != null ? child.transform.parent : null;
                var parentId = parentTransform != null
                    ? DccMcpObjectIdentity.GetId(parentTransform.gameObject)
                    : string.Empty;

                var subtreeSnapshot = child != null
                    ? SerializeSubtree(child)
                    : new JObject();

                var canonical = new JObject
                {
                    ["instance_id"] = childId,
                    ["name"] = childName,
                    ["parent_instance_id"] = parentId,
                    ["subtree"] = subtreeSnapshot,
                }.ToString(Formatting.None);

                var item = new JObject
                {
                    ["instance_id"] = string.IsNullOrEmpty(childId) ? (JToken)JValue.CreateNull() : childId,
                    ["name"] = childName,
                    ["parent_instance_id"] = string.IsNullOrEmpty(parentId) ? (JToken)JValue.CreateNull() : parentId,
                };

                entries.Add(new OverrideEntry(parentId + "|" + childName + "|" + childId, canonical, item));
            }
        }

        private static void CollectRemovedGameObjects(
            GameObject root,
            List<OverrideEntry> entries)
        {
#if UNITY_2022_2_OR_NEWER
            var removed = PrefabUtility.GetRemovedGameObjects(root);
            if (removed == null)
            {
                return;
            }

            for (var i = 0; i < removed.Count; i++)
            {
                var entry = removed[i];
                var assetGo = entry == null ? null : entry.assetGameObject;
                var parentInInstance = entry == null ? null : entry.parentOfRemovedGameObjectInInstance;
                var assetGoId = assetGo != null ? DccMcpObjectIdentity.GetId(assetGo) : string.Empty;
                var assetGoName = assetGo != null ? assetGo.name : string.Empty;
                var parentId = parentInInstance != null
                    ? DccMcpObjectIdentity.GetId(parentInInstance)
                    : string.Empty;
                var parentName = parentInInstance != null ? parentInInstance.name : string.Empty;

                var canonical = new JObject
                {
                    ["asset_game_object_id"] = assetGoId,
                    ["asset_game_object_name"] = assetGoName,
                    ["parent_instance_id"] = parentId,
                    ["parent_name"] = parentName,
                }.ToString(Formatting.None);

                var item = new JObject
                {
                    ["asset_game_object_id"] = string.IsNullOrEmpty(assetGoId) ? (JToken)JValue.CreateNull() : assetGoId,
                    ["asset_game_object_name"] = assetGoName,
                    ["parent_instance_id"] = string.IsNullOrEmpty(parentId) ? (JToken)JValue.CreateNull() : parentId,
                    ["parent_name"] = parentName,
                };

                entries.Add(new OverrideEntry(parentId + "|" + assetGoName + "|" + assetGoId, canonical, item));
            }
#endif
        }

        private static JObject SerializeSubtree(GameObject root)
        {
            var components = new JArray();
            var attached = root.GetComponents<Component>();
            for (var i = 0; i < attached.Length; i++)
            {
                var component = attached[i];
                if (component == null)
                {
                    components.Add(new JObject { ["missing_script"] = true });
                    continue;
                }
                components.Add(new JObject
                {
                    ["component_id"] = DccMcpObjectIdentity.GetId(component),
                    ["component_type"] = component.GetType().FullName,
                    ["serialized"] = EditorJsonUtility.ToJson(component),
                });
            }

            var children = new JArray();
            var transform = root.transform;
            for (var i = 0; i < transform.childCount; i++)
            {
                children.Add(SerializeSubtree(transform.GetChild(i).gameObject));
            }

            return new JObject
            {
                ["instance_id"] = DccMcpObjectIdentity.GetId(root),
                ["name"] = root.name,
                ["active_self"] = root.activeSelf,
                ["tag"] = root.tag,
                ["layer"] = root.layer,
                ["sibling_index"] = transform.GetSiblingIndex(),
                ["serialized"] = EditorJsonUtility.ToJson(root),
                ["components"] = components,
                ["children"] = children,
            };
        }

        private static string ComputeFingerprint(
            string instanceId,
            string assetPath,
            string assetGuid,
            string status,
            List<OverrideEntry> modified,
            List<OverrideEntry> addedComponents,
            List<OverrideEntry> removedComponents,
            List<OverrideEntry> addedGameObjects,
            List<OverrideEntry> removedGameObjects)
        {
            var builder = new StringBuilder();
            builder.Append(instanceId).Append('\n');
            builder.Append(assetPath).Append('\n');
            builder.Append(assetGuid).Append('\n');
            builder.Append(status).Append('\n');
            AppendCanonical(builder, "M", modified);
            AppendCanonical(builder, "AC", addedComponents);
            AppendCanonical(builder, "RC", removedComponents);
            AppendCanonical(builder, "AG", addedGameObjects);
            AppendCanonical(builder, "RG", removedGameObjects);

            using (var hash = SHA256.Create())
            {
                var bytes = hash.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString()));
                return BitConverter.ToString(bytes).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static void AppendCanonical(
            StringBuilder builder,
            string prefix,
            List<OverrideEntry> entries)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                builder.Append(prefix).Append(':').Append(entries[i].Canonical).Append('\n');
            }
        }

        private static JArray TakeBounded(
            List<OverrideEntry> entries,
            ref int budget,
            ref bool truncated)
        {
            var items = new JArray();
            for (var i = 0; i < entries.Count; i++)
            {
                if (budget <= 0)
                {
                    truncated = true;
                    break;
                }
                items.Add(entries[i].Item);
                budget--;
            }
            return items;
        }

        private static int CompareOverrideEntries(OverrideEntry left, OverrideEntry right)
        {
            var result = string.CompareOrdinal(left.SortKey, right.SortKey);
            if (result != 0)
            {
                return result;
            }
            return string.CompareOrdinal(left.Canonical, right.Canonical);
        }

        private static GameObject RequireSceneGameObject(JObject parameters, string name)
        {
            var token = parameters[name];
            if (token == null || (token.Type != JTokenType.String && token.Type != JTokenType.Integer))
            {
                throw new InvalidOperationException(name + " must be a string or integer Unity object ID.");
            }

            var raw = token.Type == JTokenType.String ? (string)token : token.ToString();
            string normalized;
            if (!DccMcpObjectIdentity.TryNormalize(raw, out normalized))
            {
                throw new InvalidOperationException(name + " is not a valid Unity object ID.");
            }

            var target = DccMcpObjectIdentity.Resolve(normalized) as GameObject;
            if (target == null)
            {
                throw new InvalidOperationException(
                    "GameObject not found for " + name + ": " + normalized + ".");
            }

            if (EditorUtility.IsPersistent(target) || !target.scene.IsValid())
            {
                throw new InvalidOperationException(
                    "Target GameObject must belong to a loaded scene; direct prefab assets are unsupported.");
            }

            return target;
        }

        private static GameObject RequireOutermostPrefabInstanceRoot(JObject parameters, string name)
        {
            var go = RequireSceneGameObject(parameters, name);
            if (!PrefabUtility.IsPartOfPrefabInstance(go))
            {
                throw new InvalidOperationException("Target GameObject is not a Prefab instance.");
            }
            if (!PrefabUtility.IsOutermostPrefabInstanceRoot(go))
            {
                var outermost = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
                var hint = outermost != null
                    ? " Use outermost root instance_id " + DccMcpObjectIdentity.GetId(outermost) + "."
                    : string.Empty;
                throw new InvalidOperationException(
                    "Target GameObject must be the outermost Prefab instance root." + hint);
            }
            return go;
        }

        private static string RequirePrefabAssetPath(JObject parameters, string name)
        {
            var token = parameters[name];
            if (token == null || token.Type != JTokenType.String)
            {
                throw new InvalidOperationException(name + " must be a string.");
            }
            return ValidateProjectPrefabAssetPath((string)token);
        }

        private static string RequireFingerprint(JObject parameters, string name)
        {
            var token = parameters[name];
            if (token == null || token.Type != JTokenType.String)
            {
                throw new InvalidOperationException(name + " is required.");
            }
            var value = (string)token;
            if (string.IsNullOrEmpty(value) || value.Length != Sha256HexLength || !IsLowerHex(value))
            {
                throw new InvalidOperationException(
                    name + " must be a 64-character lowercase SHA-256 hex string.");
            }
            return value;
        }

        private static bool IsLowerHex(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                var valid = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!valid)
                {
                    return false;
                }
            }
            return true;
        }

        private static bool ReadOptionalBool(JObject parameters, string name, bool defaultValue)
        {
            var token = parameters[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return defaultValue;
            }
            if (token.Type != JTokenType.Boolean)
            {
                throw new InvalidOperationException(name + " must be a boolean.");
            }
            return (bool)token;
        }

        private static int ReadOptionalBoundedInt(
            JObject parameters,
            string name,
            int defaultValue,
            int minimum,
            int maximum)
        {
            var token = parameters[name];
            if (token == null || token.Type == JTokenType.Null)
            {
                return defaultValue;
            }
            if (token.Type != JTokenType.Integer)
            {
                throw new InvalidOperationException(name + " must be an integer.");
            }
            var value = (long)token;
            if (value < minimum || value > maximum)
            {
                throw new InvalidOperationException(
                    name + " must be between " + minimum + " and " + maximum + ".");
            }
            return (int)value;
        }

        private static void EnsureParentFolderExists(string assetPath)
        {
            var lastSlash = assetPath.LastIndexOf('/');
            if (lastSlash <= "Assets".Length)
            {
                return;
            }

            var folderPath = assetPath.Substring(0, lastSlash);
            if (AssetDatabase.IsValidFolder(folderPath))
            {
                return;
            }

            var parts = folderPath.Split('/');
            var current = parts[0];
            for (var i = 1; i < parts.Length; i++)
            {
                var next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    DccMcpJobs.EnsureProjectAssetPathSafe(next);
                    var guid = AssetDatabase.CreateFolder(current, parts[i]);
                    if (string.IsNullOrEmpty(guid))
                    {
                        throw new InvalidOperationException(
                            "Failed to create destination folder: " + next + ".");
                    }
                }
                current = next;
            }
        }

        private static string ResolveProjectFullPath(string assetPath)
        {
            var projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(
                projectRoot,
                assetPath.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static string Truncate(string value, int maxCharacters)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxCharacters)
            {
                return value ?? string.Empty;
            }
            return value.Substring(0, maxCharacters);
        }

        private sealed class OverrideEntry
        {
            internal readonly string SortKey;
            internal readonly string Canonical;
            internal readonly JObject Item;

            internal OverrideEntry(string sortKey, string canonical, JObject item)
            {
                SortKey = sortKey;
                Canonical = canonical;
                Item = item;
            }
        }
    }
}
