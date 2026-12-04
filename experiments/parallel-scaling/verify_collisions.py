"""Target the specialized parser's collision, grow, line length and tail paths."""
import json
from pathlib import Path
import subprocess

from reproduce import ENV, ROOT, build, dotnet

PACKED = "S043983"
DISPLACED = "S300695"
LONG = "L0032319"

def validate(order, path, env):
    data = [f"{key};1.0\r\n" for key in order]
    data += [f"{key};-2.0\r\n" for key in order]
    data += [f"T{index:06d};0.0\r\n" for index in range(400)]
    data += [f"{'x' * 100};-99.9\r\n", f"{PACKED};5.0\r\n", f"{LONG};8.0\r\n",
             f"{DISPLACED};11.0"]
    path.write_bytes("".join(data).encode("utf-8"))
    expected = subprocess.check_output(dotnet("oracle", "reference", path), cwd=ROOT, env=env, stderr=subprocess.DEVNULL)
    for mode in ("opt-packed-tag-hit-v512", "opt-packed-fast-tag-v512"):
        proc = subprocess.run(dotnet("parser", mode, path, 1, 128), cwd=ROOT, env=env, capture_output=True, check=True)
        if proc.stdout != expected or json.loads(proc.stderr)["rows"] != len(data):
            raise RuntimeError(f"Canonical parity failed for {mode}, insert order {order}.")
        if env.get("DOTNET_EnableAVX512") == "0" and json.loads(proc.stderr)["avx512bw"]:
            raise RuntimeError("The AVX-512 disable switch was not honored.")

def main():
    build(("parser", "oracle"))
    folder = ROOT / "reproduction"
    folder.mkdir(exist_ok=True)
    orders = [(LONG, PACKED, DISPLACED), (PACKED, DISPLACED, LONG)]
    # PACKED and LONG share 0x2e9d07b3. DISPLACED shares their low ten index bits.
    # Growth from the initial 256-slot table preserves the collision through 1,024 slots.
    for order in orders:
        validate(order, folder / "collision-fixture.txt", ENV)
        validate(order, folder / "collision-fixture.txt", dict(ENV, DOTNET_EnableAVX512="0"))
    invalid = folder / "invalid-fixture.txt"
    invalid.write_bytes(b"x" * 101 + b";1.0\n")
    code = subprocess.run(dotnet("parser", "opt-packed-fast-tag-v512", invalid, 1, 128),
                          cwd=ROOT, env=ENV, capture_output=True).returncode
    if code == 0:
        raise RuntimeError("Specialized parser accepted a station name longer than 100 bytes.")
    print("PASS: eight reference comparisons and the overlong-name rejection")

if __name__ == "__main__":
    main()
