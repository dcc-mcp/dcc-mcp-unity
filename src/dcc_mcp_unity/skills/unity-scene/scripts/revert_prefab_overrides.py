from typing import Union

from dcc_mcp_core.skill import skill_entry, skill_error, skill_success

from dcc_mcp_unity.bridge import call_host


@skill_entry
def main(
    instance_id: Union[int, str],
    **_kwargs,
):
    if isinstance(instance_id, bool) or not isinstance(instance_id, (int, str)):
        return skill_error("instance_id must be an integer or decimal string Unity object ID.")
    result = call_host("prefabs.revert_overrides", {"instance_id": instance_id})
    return skill_success("Unity Prefab instance overrides reverted.", **result)


if __name__ == "__main__":
    from dcc_mcp_core.skill import run_main

    run_main(main)
