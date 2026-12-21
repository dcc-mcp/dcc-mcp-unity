import importlib.util
import json
import re
from pathlib import Path

import pytest
import yaml
from dcc_mcp_core import DeferredToolResult
from dcc_mcp_core.bridge import BridgeRpcError
from dcc_mcp_core.skill import skill_error
from jsonschema import Draft7Validator

import dcc_mcp_unity.job_result as job_results
from dcc_mcp_unity.job_result import job_state_result

ROOT = Path(__file__).parents[1]
SKILLS = ROOT / "src" / "dcc_mcp_unity" / "skills"


def _load_script(skill: str, name: str):
    path = SKILLS / skill / "scripts" / f"{name}.py"
    spec = importlib.util.spec_from_file_location(f"test_{skill}_{name}", path)
    module = importlib.util.module_from_spec(spec)
    assert spec.loader is not None
    spec.loader.exec_module(module)
    return module


@pytest.mark.parametrize(
    ("skill", "name", "method", "arguments"),
    [
        ("unity-project", "read_text_asset", "assets.read_text", {"path": "Assets/Game.cs"}),
        ("unity-scene", "find_assets", "assets.find", {"root": "Assets", "limit": 10}),
        ("unity-scene", "inspect_asset", "assets.inspect", {"path": "Assets/A.prefab"}),
        ("unity-scene", "create_isolated_scene", "scene.create_isolated", {}),
        ("unity-scene", "reopen_exact_scene", "scene.reopen_exact", {"scene_handle": 42}),
        (
            "unity-scene",
            "reopen_exact_scene",
            "scene.reopen_exact",
            {"scene_handle": "18446744073709551615"},
        ),
        (
            "unity-scene",
            "save_exact_scene",
            "scene.save_exact",
            {"scene_handle": "18446744073709551615", "path": "Assets/Layout.unity"},
        ),
        (
            "unity-scene",
            "instantiate_prefab",
            "scene.instantiate_prefab",
            {
                "scene_handle": "18446744073709551615",
                "path": "Assets/Module.prefab",
                "expected_dependency_hash": "a" * 32,
            },
        ),
        ("unity-scene", "list_components", "components.list", {"instance_id": -123}),
        ("unity-scene", "list_components", "components.list", {"instance_id": "123"}),
        (
            "unity-project",
            "configure_sprite_importer",
            "assets.configure_sprite",
            {
                "path": "Assets/Art/Hero.png",
                "pixels_per_unit": 128,
                "filter_mode": "point",
            },
        ),
        (
            "unity-project",
            "upsert_text_asset",
            "assets.upsert_text",
            {
                "request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b",
                "path": "Assets/Game.cs",
                "content": "class Game {}\n",
                "expected_sha256": "absent",
            },
        ),
        (
            "unity-project",
            "refresh_and_compile",
            "project.refresh_and_compile",
            {"request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b"},
        ),
        (
            "unity-project",
            "set_play_mode",
            "editor.set_play_mode",
            {"request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b", "play": True},
        ),
        (
            "unity-project",
            "build_windows_player",
            "project.build_windows_player",
            {"request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b"},
        ),
        (
            "unity-project",
            "build_android_player",
            "project.build_android_player",
            {
                "request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b",
                "artifact_kind": "aab",
            },
        ),
        (
            "unity-project",
            "run_tests",
            "project.run_tests",
            {
                "request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b",
                "test_mode": "edit_mode",
                "test_names": ["Example.Tests.GameRulesTests"],
            },
        ),
        (
            "unity-diagnostics",
            "inspect_job",
            "jobs.inspect",
            {"request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b"},
        ),
        (
            "unity-diagnostics",
            "capture_game_view",
            "editor.capture_game_view",
            {"request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b"},
        ),
    ],
)
def test_game_authoring_wrappers_forward_only_typed_arguments(
    monkeypatch, skill, name, method, arguments
):
    module = _load_script(skill, name)
    calls = []
    monkeypatch.setattr(
        module,
        "call_host",
        lambda method, params=None: (
            calls.append((method, params)) or {"state": "queued", "phase": "queued"}
        ),
    )

    result = module.main(**arguments, ignored_core_metadata=True)

    if name in {
        "upsert_text_asset",
        "refresh_and_compile",
        "set_play_mode",
        "build_windows_player",
        "build_android_player",
        "run_tests",
        "capture_game_view",
    }:
        assert isinstance(result, DeferredToolResult)
    else:
        assert result["success"] is True
    assert calls == [(method, arguments)]


def test_tuanjie_ai_wrapper_preserves_native_envelope(monkeypatch):
    module = _load_script("unity-tuanjie-ai", "execute_tuanjie_ai")
    native_result = {
        "success": True,
        "message": "Session assets listed.",
        "prompt": "Select an asset.",
        "assets": [],
    }
    monkeypatch.setattr(module, "call_host", lambda *_args, **_kwargs: native_result)

    result = module.main(tool_name="list_session_assets", parameters={})

    assert result["success"] is True
    assert result["context"]["native_result"] == native_result


def test_tuanjie_ai_wrapper_propagates_native_failure(monkeypatch):
    module = _load_script("unity-tuanjie-ai", "execute_tuanjie_ai")
    native_result = {"success": False, "message": "'session_id' parameter is required"}
    monkeypatch.setattr(module, "call_host", lambda *_args, **_kwargs: native_result)

    result = module.main(tool_name="list_session_assets", parameters={})

    assert result["success"] is False
    assert result["error"] == native_result["message"]
    assert result["context"]["native_result"] == native_result


def test_game_authoring_manifests_declare_the_bounded_surface():
    project = (SKILLS / "unity-project" / "tools.yaml").read_text(encoding="utf-8")
    diagnostics = (SKILLS / "unity-diagnostics" / "tools.yaml").read_text(encoding="utf-8")

    for name in (
        "read_text_asset",
        "configure_sprite_importer",
        "upsert_text_asset",
        "refresh_and_compile",
        "set_play_mode",
        "build_windows_player",
        "build_android_player",
        "run_tests",
    ):
        assert f"- name: {name}" in project
    for name in ("inspect_job", "capture_game_view"):
        assert f"- name: {name}" in diagnostics

    assert "maxLength: 262144" in project
    assert "DCC_MCP_UNITY_ALLOW_SOURCE_WRITES=1" in project
    assert "enum: [absent]" not in project
    assert project.count("pattern: '") >= 5
    assert "deferred_hint: true" not in project + diagnostics
    assert "queued/running/completed" not in project


@pytest.mark.parametrize("name", ["instantiate_prefab", "save_exact_scene", "reopen_exact_scene"])
def test_scene_handle_schemas_preserve_decimal_strings_and_bound_legacy_integers(name):
    manifest = yaml.safe_load((SKILLS / "unity-scene" / "tools.yaml").read_text("utf-8"))
    tool = next(tool for tool in manifest["tools"] if tool["name"] == name)
    schema = tool["input_schema"]["properties"]["scene_handle"]
    validator = Draft7Validator(schema)
    for value in ("18446744073709551615", "9007199254740993", "-2147483648", 42, -2147483648):
        assert validator.is_valid(value), value
    for value in (None, True, 42.5, 2147483648, 9007199254740993, "", "1e3", " 42", "+42"):
        assert not validator.is_valid(value), value


def test_scene_handle_wire_conversion_is_shared_and_does_not_narrow_to_int():
    editor = ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor"
    identity = (editor / "DccMcpSceneIdentity.cs").read_text("utf-8")
    commands = (editor / "DccMcpCommands.cs").read_text("utf-8")
    reuse = (editor / "DccMcpAssetReuse.cs").read_text("utf-8")
    assert "#if UNITY_6000_5_OR_NEWER" in identity
    assert "scene.handle.GetRawData().ToString(CultureInfo.InvariantCulture)" in identity
    assert "scene.handle.ToString(CultureInfo.InvariantCulture)" in identity
    assert "DccMcpSceneIdentity.Require(p)" in reuse
    assert '["scene_handle"] = DccMcpSceneIdentity.GetId(scene)' in commands
    assert '["scene_handle"] = DccMcpSceneIdentity.GetId(scene)' in reuse
    assert '(int?)p["scene_handle"]' not in reuse
    assert ".handle == handle.Value" not in reuse


def test_exact_scene_save_reuses_complete_dirty_snapshot_before_native_save():
    editor = ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor"
    reuse = (editor / "DccMcpAssetReuse.cs").read_text("utf-8")
    commands = (editor / "DccMcpCommands.cs").read_text("utf-8")
    snapshot = reuse.index("DccMcpDirtyAssets.Inspect(new JObject())")
    guard = reuse.index("RequireSafeLoadedAssets(snapshot)", snapshot)
    native = reuse.index("EditorSceneManager.SaveScene(scene, path)", guard)
    assert snapshot < guard < native
    assert "IsSavingScene = false;" in reuse
    assert "DccMcpAssetReuse.IsSavingScene" in commands
    assert "scene.save_exact" in commands and "editor.inspect_dirty_assets" in commands
    assert "SaveAssets(" not in reuse
    assert "EditorUtility.SetDirty" not in reuse
    assert "DccMcpObjectIdentity.Resolve(" not in reuse
    assert "Resources.FindObjectsOfTypeAll<UnityEngine.Object>()" in reuse


def test_project_asset_schemas_reject_traversal_and_backslashes():
    manifest = yaml.safe_load((SKILLS / "unity-project" / "tools.yaml").read_text("utf-8"))
    tools = {tool["name"]: tool for tool in manifest["tools"]}
    for name in ("read_text_asset", "upsert_text_asset", "configure_sprite_importer"):
        pattern = tools[name]["input_schema"]["properties"]["path"]["pattern"]
        valid = (
            "Assets/Art/Hero.png"
            if name == "configure_sprite_importer"
            else "Assets/Game/Scripts/Player.cs"
        )
        assert re.fullmatch(pattern, valid)
        extension = "png" if name == "configure_sprite_importer" else "cs"
        for invalid in (
            f"Assets/../ProjectSettings/Probe.{extension}",
            f"Assets/./Player.{extension}",
            rf"Assets\Game\Player.{extension}",
            f"Assets/Game/../Player.{extension}",
        ):
            assert re.fullmatch(pattern, invalid) is None


def test_sprite_importer_reuses_the_project_reparse_boundary():
    package = ROOT / "src" / "dcc_mcp_unity" / "unity_package"
    commands = (package / "Editor" / "DccMcpCommands.cs").read_text(encoding="utf-8")
    jobs = (package / "Editor" / "DccMcpJobs.cs").read_text(encoding="utf-8")

    assert "DccMcpJobs.EnsureProjectAssetPathSafe(path);" in commands
    assert "internal static void EnsureProjectAssetPathSafe" in jobs
    assert "EnsureNoReparsePoints(fullPath);" in jobs


def test_job_tool_schemas_publish_states_and_accept_the_standard_error_envelope():
    job_tools = []
    for skill in ("unity-project", "unity-diagnostics"):
        manifest = yaml.safe_load((SKILLS / skill / "tools.yaml").read_text("utf-8"))
        job_tools.extend(
            tool
            for tool in manifest["tools"]
            if tool["name"]
            in {
                "upsert_text_asset",
                "refresh_and_compile",
                "set_play_mode",
                "build_windows_player",
                "build_android_player",
                "run_tests",
                "inspect_job",
                "capture_game_view",
            }
        )

    assert len(job_tools) == 8
    standard_error = skill_error("failed", "transport error")
    successful_job = {
        "success": True,
        "message": "Unity job is queued.",
        "prompt": None,
        "error": None,
        "context": {"state": "queued", "phase": "queued"},
    }
    incomplete_success = {**successful_job, "context": {}}
    for tool in job_tools:
        schema = tool["output_schema"]
        context = schema["properties"]["context"]
        validator = Draft7Validator(schema)
        assert schema["required"] == ["success", "message", "prompt", "error", "context"]
        assert schema["properties"]["prompt"]["type"] == ["string", "null"]
        assert schema["properties"]["error"]["type"] == ["string", "null"]
        assert standard_error["context"] == {}
        validator.validate(standard_error)
        validator.validate(successful_job)
        assert not validator.is_valid(incomplete_success)
        assert context["properties"]["state"]["enum"] == [
            "queued",
            "running",
            "succeeded",
            "failed",
        ]
        assert tool["annotations"]["deferred_hint"] is False
        if tool["name"] != "inspect_job":
            assert tool["execution"] == "async"
            assert tool["timeout_hint_secs"] == 3600


def test_utf8_text_limit_fits_the_bridge_after_worst_case_json_escaping(monkeypatch):
    module = _load_script("unity-project", "upsert_text_asset")
    calls = []
    monkeypatch.setattr(module, "call_host", lambda *_args, **_kwargs: calls.append(True))

    result = module.main(
        request_id="778e72dd-e536-4ff8-aad0-9b752ab61c3b",
        path="Assets/Game.cs",
        content="\u00e9" * (128 * 1024 + 1),
        expected_sha256="absent",
    )

    assert result["success"] is False
    assert "256 KiB" in result["error"]
    assert calls == []
    escaped = json.dumps({"content": "\u00e9" * (128 * 1024)}).encode("utf-8")
    assert len(escaped) + 64 * 1024 < 900 * 1024


def test_text_wrapper_rejects_json_unsafe_controls_before_transport(monkeypatch):
    module = _load_script("unity-project", "upsert_text_asset")
    calls = []
    monkeypatch.setattr(module, "call_host", lambda *_args, **_kwargs: calls.append(True))

    result = module.main(
        request_id="778e72dd-e536-4ff8-aad0-9b752ab61c3b",
        path="Assets/Game.cs",
        content="unsafe\u0000text",
        expected_sha256="absent",
    )

    assert result["success"] is False
    assert "control characters" in result["error"]
    assert calls == []


def test_invalid_host_job_state_uses_schema_safe_error_context():
    result = job_state_result("Unity operation", {"state": "complete", "phase": "done"})

    assert result["success"] is False
    assert "state" not in result["context"]
    assert result["context"]["returned_state"] == "complete"


def test_running_host_job_defers_until_unity_reports_terminal_state(monkeypatch):
    snapshots = iter(
        [
            BridgeRpcError(
                -32000,
                "Unity job was not found for request_id: 778e72dd-e536-4ff8-aad0-9b752ab61c3b",
            ),
            {"state": "running", "phase": "tests"},
            {"state": "succeeded", "phase": "complete", "result": {"passed": 1}},
        ]
    )

    def inspect_job(*_args, **_kwargs):
        snapshot = next(snapshots)
        if isinstance(snapshot, Exception):
            raise snapshot
        return snapshot

    monkeypatch.setattr(
        job_results,
        "call_host",
        inspect_job,
        raising=False,
    )

    deferred = job_state_result(
        "Unity Test Runner",
        {
            "request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b",
            "state": "queued",
            "phase": "queued",
        },
    )

    assert isinstance(deferred, DeferredToolResult)
    assert deferred.check_is_finished() is None
    assert deferred.check_is_finished() is None
    result = deferred.check_is_finished()
    assert result["success"] is True
    assert result["context"]["state"] == "succeeded"
    assert result["context"]["result"] == {"passed": 1}


@pytest.mark.parametrize(
    ("state", "expected_success"),
    [("succeeded", True), ("failed", False)],
)
def test_submit_wrapper_preserves_terminal_job_state(monkeypatch, state, expected_success):
    module = _load_script("unity-project", "upsert_text_asset")
    host_result = {
        "request_id": "778e72dd-e536-4ff8-aad0-9b752ab61c3b",
        "state": state,
        "phase": "complete",
    }
    if state == "failed":
        host_result["error"] = "compile failed"
    monkeypatch.setattr(module, "call_host", lambda *_args, **_kwargs: host_result)

    result = module.main(
        request_id="778e72dd-e536-4ff8-aad0-9b752ab61c3b",
        path="Assets/Game.cs",
        content="class Game {}\n",
        expected_sha256="absent",
    )

    assert result["success"] is expected_success
    assert result["context"]["state"] == state
    assert state in result["message"]
    assert "submitted" not in result["message"].lower()


def test_editor_job_protocol_is_persistent_fail_closed_and_bounded():
    editor = ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor"
    commands = (editor / "DccMcpCommands.cs").read_text(encoding="utf-8")
    jobs = (editor / "DccMcpJobs.cs").read_text(encoding="utf-8")

    for method in (
        "assets.read_text",
        "assets.upsert_text",
        "project.refresh_and_compile",
        "editor.set_play_mode",
        "jobs.inspect",
        "project.build_windows_player",
        "project.build_android_player",
        "project.run_tests",
        "editor.capture_game_view",
    ):
        assert method in commands

    assert "SessionState.GetString" in jobs
    assert "SessionState.SetString" in jobs
    assert '"queued"' in jobs
    assert '"running"' in jobs
    assert '"succeeded"' in jobs
    assert '"failed"' in jobs
    assert "Guid.TryParseExact" in jobs
    assert "same request_id was already used with different parameters" in jobs
    assert "another mutating unity job is queued or running" in jobs.lower()
    assert '"DCC_MCP_UNITY_ALLOW_SOURCE_WRITES"' in jobs
    assert '"1"' in jobs
    assert "MaxTextAssetBytes = 256 * 1024" in jobs
    assert "AcquireAssetWriteLock" in jobs
    assert "File.Replace(temporaryPath, targetPath, backupPath)" in jobs
    assert "VerifyOpenedPath" in jobs
    assert "FileAttributes.ReparsePoint" in jobs
    assert "File.Replace" in jobs
    assert "EditorBuildSettings.scenes" in jobs
    assert "SwitchActiveBuildTarget" in jobs
    assert "activeBuildTarget" in jobs
    assert "openScene.isDirty" in jobs
    assert '"Builds", "DccMcp"' in jobs
    assert "BuildTarget.StandaloneWindows64" in jobs
    assert "BuildTarget.Android" in jobs
    assert "BuildPipeline.IsBuildTargetSupported" in jobs
    assert "EditorUserBuildSettings.buildAppBundle" in jobs
    assert 'ReadAndroidSigningSetting("useCustomKeystore")' in jobs
    assert "signing secrets are never accepted" in jobs
    assert "HashFile(outputPath)" in jobs
    assert '"DccMcpGame_Data"' in jobs
    assert "ScreenCapture.CaptureScreenshot" in jobs
    assert 'GetType("UnityEditor.GameView")' in jobs
    assert "capture_after_frame" in jobs
    assert "ImageConversion.LoadImage" in jobs
    assert "Game View capture requires Play Mode" in jobs
    assert "CompileAssemblyFromSource" not in jobs
    assert "Process.Start" not in jobs


def test_android_build_contract_is_typed_and_never_accepts_signing_secrets():
    manifest = yaml.safe_load((SKILLS / "unity-project" / "tools.yaml").read_text("utf-8"))
    tool = next(tool for tool in manifest["tools"] if tool["name"] == "build_android_player")
    properties = tool["input_schema"]["properties"]

    assert set(properties) == {"request_id", "artifact_kind"}
    assert properties["artifact_kind"]["enum"] == ["apk", "aab"]
    assert tool["input_schema"]["additionalProperties"] is False
    result = tool["output_schema"]["properties"]["context"]["properties"]["result"]
    assert {
        "target",
        "artifact_kind",
        "build_report_outcome",
        "errors",
        "warnings",
        "duration_seconds",
        "scenes",
    } <= set(result["required"])
    succeeded_requirement = result["allOf"][0]["then"]["required"]
    assert set(succeeded_requirement) == {"relative_path", "bytes", "sha256"}
    assert "password" not in json.dumps(tool).lower()


def test_typed_test_runner_uses_bounded_exact_filters_and_native_nunit_evidence():
    editor = ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor"
    runner = "\n".join(
        (editor / name).read_text(encoding="utf-8")
        for name in ("DccMcpTestRunner.cs", "DccMcpTestFrameworkBridge.cs")
    )
    jobs = (editor / "DccMcpJobs.cs").read_text(encoding="utf-8")

    assert "UnityEditor.TestTools.TestRunner.Api.TestRunnerApi" in runner
    assert "UnityEditor.TestTools.TestRunner.CommandLineTest.ResultsSavingCallbacks" in runner
    assert '"Builds"' in runner and '"DccMcp"' in runner and '"Tests"' in runner
    assert "MaxTestNames = 128" in runner
    assert "test_names" in runner
    assert "edit_mode" in runner
    assert "play_mode" in runner
    assert "Process.Start" not in runner
    assert "Unity.exe" not in runner
    assert "command_line" not in runner.lower()
    assert "HideAndDontSave" not in runner
    assert "EnsureCallback" in runner
    assert "RestoreTestCallbackAfterReload" in jobs


def test_source_write_security_contract_bounds_external_writer_and_reparse_races():
    jobs = (
        ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor" / "DccMcpJobs.cs"
    ).read_text(encoding="utf-8")
    documentation = "\n".join(
        path.read_text(encoding="utf-8")
        for path in (
            ROOT / "README.md",
            ROOT / "docs" / "architecture-benchmark.md",
            ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "README.md",
        )
    ).lower()

    assert "file.replace(backup" not in jobs.lower()
    assert "preserved conflict backup" in jobs.lower()
    assert "File.Exists(current) || Directory.Exists(current)" not in jobs
    assert "CheckReparsePointIfPresent(current)" in jobs
    assert "cooperative" in documentation
    assert "same-user" in documentation
    assert "conflict backup" in documentation


def test_component_listing_accepts_unmodified_legacy_and_modern_ids():
    tools = yaml.safe_load((SKILLS / "unity-scene/tools.yaml").read_text())["tools"]
    schema = next(tool["input_schema"] for tool in tools if tool["name"] == "list_components")
    validator = Draft7Validator(schema)
    assert validator.is_valid({"instance_id": -123})
    assert validator.is_valid({"instance_id": "18446744073709551615"})
    assert not validator.is_valid({"instance_id": "name matching"})


def test_prefab_tool_schemas_and_annotations():
    manifest = yaml.safe_load((SKILLS / "unity-scene" / "tools.yaml").read_text(encoding="utf-8"))
    tools = {tool["name"]: tool for tool in manifest["tools"]}
    expected_names = {
        "inspect_prefab_instance",
        "save_prefab",
        "apply_prefab_overrides",
        "revert_prefab_overrides",
    }
    assert expected_names <= set(tools)

    inspect_tool = tools["inspect_prefab_instance"]
    assert inspect_tool["annotations"]["read_only_hint"] is True
    assert inspect_tool["annotations"]["destructive_hint"] is False
    assert inspect_tool["annotations"]["idempotent_hint"] is True
    assert inspect_tool["annotations"]["deferred_hint"] is False
    inspect_validator = Draft7Validator(inspect_tool["input_schema"])
    assert inspect_validator.is_valid({"instance_id": -123})
    assert inspect_validator.is_valid({"instance_id": "18446744073709551615", "max_overrides": 50})
    assert not inspect_validator.is_valid({"instance_id": "by-name"})
    assert not inspect_validator.is_valid({"instance_id": 1, "max_overrides": 0})
    assert not inspect_validator.is_valid({"instance_id": 1, "max_overrides": 501})

    save_tool = tools["save_prefab"]
    assert save_tool["annotations"]["read_only_hint"] is False
    assert save_tool["annotations"]["destructive_hint"] is True
    save_validator = Draft7Validator(save_tool["input_schema"])
    assert save_validator.is_valid(
        {"instance_id": "42", "asset_path": "Assets/Prefabs/Hero.prefab"}
    )
    assert save_validator.is_valid(
        {
            "instance_id": 42,
            "asset_path": "Assets/Hero.prefab",
            "connect": False,
            "overwrite": True,
        }
    )
    for bad_path in (
        "Assets/../Outside.prefab",
        "Assets/./Hero.prefab",
        r"Assets\Prefabs\Hero.prefab",
        "Packages/com.example/Hero.prefab",
        "Assets/Prefabs/Hero.unity",
        "/abs/Hero.prefab",
        "Hero.prefab",
    ):
        assert not save_validator.is_valid({"instance_id": "42", "asset_path": bad_path}), bad_path

    apply_tool = tools["apply_prefab_overrides"]
    assert apply_tool["annotations"]["read_only_hint"] is False
    assert apply_tool["annotations"]["destructive_hint"] is True
    apply_validator = Draft7Validator(apply_tool["input_schema"])
    assert apply_validator.is_valid({"instance_id": "42", "expected_fingerprint": "a" * 64})
    assert not apply_validator.is_valid({"instance_id": "42"})
    assert not apply_validator.is_valid({"instance_id": "42", "expected_fingerprint": "A" * 64})
    assert not apply_validator.is_valid({"instance_id": "42", "expected_fingerprint": "abc"})

    revert_tool = tools["revert_prefab_overrides"]
    assert revert_tool["annotations"]["read_only_hint"] is False
    assert revert_tool["annotations"]["destructive_hint"] is True
    revert_validator = Draft7Validator(revert_tool["input_schema"])
    assert revert_validator.is_valid({"instance_id": "42"})
    assert not revert_validator.is_valid({"instance_id": "not-an-id"})

    for name in expected_names:
        out_validator = Draft7Validator(tools[name]["output_schema"])
        out_validator.validate(skill_error("failed", "bridge error"))
        assert not out_validator.is_valid(
            {
                "success": True,
                "message": "ok",
                "prompt": None,
                "error": None,
                "context": {},
            }
        )


def test_prefab_wrappers_reject_invalid_inputs_before_transport(monkeypatch):
    calls = []

    save_mod = _load_script("unity-scene", "save_prefab")
    monkeypatch.setattr(save_mod, "call_host", lambda *args: calls.append(args))
    for bad_path in (
        "Assets/../Escape.prefab",
        "Assets/./Hero.prefab",
        r"Assets\Hero.prefab",
        "Packages/foo/Hero.prefab",
        "Assets/Hero.unity",
        "C:/tmp/Hero.prefab",
    ):
        result = save_mod.main(instance_id="42", asset_path=bad_path)
        assert result["success"] is False, bad_path
    assert calls == []

    apply_mod = _load_script("unity-scene", "apply_prefab_overrides")
    monkeypatch.setattr(apply_mod, "call_host", lambda *args: calls.append(args))
    for bad_fp in ("", "short", "A" * 64, "g" * 64):
        result = apply_mod.main(instance_id="42", expected_fingerprint=bad_fp)
        assert result["success"] is False, bad_fp
    assert calls == []

    inspect_mod = _load_script("unity-scene", "inspect_prefab_instance")
    monkeypatch.setattr(inspect_mod, "call_host", lambda *args: calls.append(args))
    assert inspect_mod.main(instance_id=True)["success"] is False
    assert inspect_mod.main(instance_id="42", max_overrides=0)["success"] is False
    assert inspect_mod.main(instance_id="42", max_overrides=501)["success"] is False
    assert calls == []

    revert_mod = _load_script("unity-scene", "revert_prefab_overrides")
    monkeypatch.setattr(revert_mod, "call_host", lambda *args: calls.append(args))
    assert revert_mod.main(instance_id=None)["success"] is False
    assert calls == []


def test_prefab_wrappers_round_trip_with_mock_bridge(monkeypatch):
    fp_before = "a" * 64
    fp_after = "b" * 64

    inspect_mod = _load_script("unity-scene", "inspect_prefab_instance")
    inspect_calls = []
    inspect_payload = {
        "instance_id": "42",
        "name": "Hero",
        "is_prefab_instance": True,
        "prefab_instance_status": "Connected",
        "is_outermost_root": True,
        "is_variant": False,
        "outermost_root_instance_id": "42",
        "prefab_asset_path": "Assets/Prefabs/Hero.prefab",
        "prefab_asset_guid": "1" * 32,
        "override_fingerprint": fp_before,
        "total_overrides": 1,
        "override_counts": {
            "modified_properties": 1,
            "added_components": 0,
            "removed_components": 0,
            "added_game_objects": 0,
            "removed_game_objects": 0,
            "total": 1,
        },
        "modified_properties": [{"property_path": "m_SortingOrder", "value": "12"}],
        "added_components": [],
        "removed_components": [],
        "added_game_objects": [],
        "removed_game_objects": [],
        "truncated": False,
    }
    monkeypatch.setattr(
        inspect_mod,
        "call_host",
        lambda method, params: inspect_calls.append((method, params)) or inspect_payload,
    )
    inspected = inspect_mod.main(instance_id="42", max_overrides=50)
    assert inspected["success"] is True
    assert inspect_calls == [
        ("prefabs.inspect_instance", {"instance_id": "42", "max_overrides": 50})
    ]
    manifest = yaml.safe_load((SKILLS / "unity-scene" / "tools.yaml").read_text(encoding="utf-8"))
    tools = {tool["name"]: tool for tool in manifest["tools"]}
    Draft7Validator(tools["inspect_prefab_instance"]["output_schema"]).validate(inspected)

    save_mod = _load_script("unity-scene", "save_prefab")
    save_calls = []
    save_payload = {
        "asset_path": "Assets/Prefabs/Hero.prefab",
        "asset_guid": "1" * 32,
        "connected": True,
        "overwrote": False,
        "instance_id": "42",
        "name": "Hero",
        "is_prefab_instance": True,
        "prefab_instance_status": "Connected",
        "is_outermost_root": True,
    }
    monkeypatch.setattr(
        save_mod,
        "call_host",
        lambda method, params: save_calls.append((method, params)) or save_payload,
    )
    saved = save_mod.main(instance_id="42", asset_path="Assets/Prefabs/Hero.prefab")
    assert saved["success"] is True
    assert save_calls == [
        (
            "prefabs.save",
            {
                "instance_id": "42",
                "asset_path": "Assets/Prefabs/Hero.prefab",
                "connect": True,
                "overwrite": False,
            },
        )
    ]
    Draft7Validator(tools["save_prefab"]["output_schema"]).validate(saved)

    apply_mod = _load_script("unity-scene", "apply_prefab_overrides")
    apply_calls = []
    apply_payload = {
        "applied": True,
        "instance_id": "42",
        "name": "Hero",
        "prefab_asset_path": "Assets/Prefabs/Hero.prefab",
        "prefab_asset_guid": "1" * 32,
        "prefab_instance_status": "Connected",
        "previous_fingerprint": fp_before,
        "override_fingerprint": fp_after,
        "applied_override_counts": inspect_payload["override_counts"],
        "applied_total_overrides": 1,
        "remaining_overrides": 0,
        "remaining_override_counts": {
            "modified_properties": 0,
            "added_components": 0,
            "removed_components": 0,
            "added_game_objects": 0,
            "total": 0,
        },
        "has_remaining_overrides": False,
    }
    monkeypatch.setattr(
        apply_mod,
        "call_host",
        lambda method, params: apply_calls.append((method, params)) or apply_payload,
    )
    applied = apply_mod.main(instance_id="42", expected_fingerprint=fp_before)
    assert applied["success"] is True
    assert apply_calls == [
        (
            "prefabs.apply_overrides",
            {"instance_id": "42", "expected_fingerprint": fp_before},
        )
    ]
    Draft7Validator(tools["apply_prefab_overrides"]["output_schema"]).validate(applied)

    revert_mod = _load_script("unity-scene", "revert_prefab_overrides")
    revert_calls = []
    revert_payload = {
        "reverted": True,
        "instance_id": "42",
        "name": "Hero",
        "prefab_asset_path": "Assets/Prefabs/Hero.prefab",
        "prefab_asset_guid": "1" * 32,
        "prefab_instance_status": "Connected",
        "previous_fingerprint": fp_before,
        "override_fingerprint": fp_after,
        "reverted_override_counts": inspect_payload["override_counts"],
        "reverted_total_overrides": 1,
        "remaining_overrides": 0,
        "remaining_override_counts": {
            "modified_properties": 0,
            "added_components": 0,
            "removed_components": 0,
            "added_game_objects": 0,
            "total": 0,
        },
        "has_remaining_overrides": False,
    }
    monkeypatch.setattr(
        revert_mod,
        "call_host",
        lambda method, params: revert_calls.append((method, params)) or revert_payload,
    )
    reverted = revert_mod.main(instance_id="42")
    assert reverted["success"] is True
    assert revert_calls == [("prefabs.revert_overrides", {"instance_id": "42"})]
    Draft7Validator(tools["revert_prefab_overrides"]["output_schema"]).validate(reverted)


def test_prefab_host_implementation_compatibility_and_guards():
    editor = ROOT / "src" / "dcc_mcp_unity" / "unity_package" / "Editor"
    prefabs = (editor / "DccMcpPrefabs.cs").read_text(encoding="utf-8")
    commands = (editor / "DccMcpCommands.cs").read_text(encoding="utf-8")

    for method in (
        "prefabs.inspect_instance",
        "prefabs.save",
        "prefabs.apply_overrides",
        "prefabs.revert_overrides",
    ):
        assert f'case "{method}"' in commands

    assert "DccMcpObjectIdentity.Resolve" in prefabs
    assert "DccMcpObjectIdentity.GetId" in prefabs
    assert "DccMcpJobs.EnsureProjectAssetPathSafe" in prefabs
    assert "SaveAsPrefabAssetAndConnect" in prefabs
    assert "SaveAsPrefabAsset(" in prefabs
    assert "ApplyPrefabInstance" in prefabs
    assert "RevertPrefabInstance" in prefabs
    assert "GetPropertyModifications" in prefabs
    assert "GetAddedComponents" in prefabs
    assert "GetRemovedComponents" in prefabs
    assert "GetAddedGameObjects" in prefabs
    assert "#if UNITY_2022_2_OR_NEWER" in prefabs
    assert "GetRemovedGameObjects" in prefabs
    assert "EditorJsonUtility.ToJson" in prefabs
    assert "SerializeSubtree" in prefabs
    assert "pass connect=false" not in prefabs
    assert "using var" not in prefabs
    assert "[InitializeOnLoad]" not in prefabs
