import re
from typing import Union

from dcc_mcp_core.skill import skill_entry, skill_error, skill_success

from dcc_mcp_unity.bridge import call_host

_PREFAB_PATH_RE = re.compile(r"^Assets(?:/(?!\.{1,2}(?:/|$))[^/\\]+)+\.prefab$")
_MAX_ASSET_PATH_LENGTH = 512


@skill_entry
def main(
    instance_id: Union[int, str],
    asset_path: str,
    connect: bool = True,
    overwrite: bool = False,
    **_kwargs,
):
    if isinstance(instance_id, bool) or not isinstance(instance_id, (int, str)):
        return skill_error("instance_id must be an integer or decimal string Unity object ID.")
    if (
        not isinstance(asset_path, str)
        or len(asset_path) > _MAX_ASSET_PATH_LENGTH
        or not _PREFAB_PATH_RE.fullmatch(asset_path)
    ):
        return skill_error(
            "asset_path must be a forward-slash .prefab path under Assets/ without traversal."
        )
    if not isinstance(connect, bool):
        return skill_error("connect must be a boolean.")
    if not isinstance(overwrite, bool):
        return skill_error("overwrite must be a boolean.")
    params = {
        "instance_id": instance_id,
        "asset_path": asset_path,
        "connect": connect,
        "overwrite": overwrite,
    }
    result = call_host("prefabs.save", params)
    return skill_success("Unity Prefab asset saved.", **result)


if __name__ == "__main__":
    from dcc_mcp_core.skill import run_main

    run_main(main)
