import re
from typing import Union

from dcc_mcp_core.skill import skill_entry, skill_error, skill_success

from dcc_mcp_unity.bridge import call_host

_FINGERPRINT_RE = re.compile(r"^[0-9a-f]{64}$")


@skill_entry
def main(
    instance_id: Union[int, str],
    expected_fingerprint: str = "",
    **_kwargs,
):
    if isinstance(instance_id, bool) or not isinstance(instance_id, (int, str)):
        return skill_error("instance_id must be an integer or decimal string Unity object ID.")
    if not isinstance(expected_fingerprint, str) or not _FINGERPRINT_RE.fullmatch(
        expected_fingerprint
    ):
        return skill_error(
            "expected_fingerprint must be a 64-character lowercase SHA-256 hex digest."
        )
    params = {
        "instance_id": instance_id,
        "expected_fingerprint": expected_fingerprint,
    }
    result = call_host("prefabs.apply_overrides", params)
    return skill_success("Unity Prefab instance overrides applied.", **result)


if __name__ == "__main__":
    from dcc_mcp_core.skill import run_main

    run_main(main)
