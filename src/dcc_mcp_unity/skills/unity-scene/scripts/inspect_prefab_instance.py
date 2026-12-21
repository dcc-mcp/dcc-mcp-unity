from typing import Optional, Union

from dcc_mcp_core.skill import skill_entry, skill_error, skill_success

from dcc_mcp_unity.bridge import call_host


@skill_entry
def main(
    instance_id: Union[int, str],
    max_overrides: Optional[int] = None,
    **_kwargs,
):
    if isinstance(instance_id, bool) or not isinstance(instance_id, (int, str)):
        return skill_error("instance_id must be an integer or decimal string Unity object ID.")
    params = {"instance_id": instance_id}
    if max_overrides is not None:
        if isinstance(max_overrides, bool) or not isinstance(max_overrides, int):
            return skill_error("max_overrides must be an integer between 1 and 500.")
        if max_overrides < 1 or max_overrides > 500:
            return skill_error("max_overrides must be between 1 and 500.")
        params["max_overrides"] = max_overrides
    result = call_host("prefabs.inspect_instance", params)
    return skill_success("Unity Prefab instance inspected.", **result)


if __name__ == "__main__":
    from dcc_mcp_core.skill import run_main

    run_main(main)
