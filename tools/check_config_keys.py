"""Checks that every setting in Server/config.json ClientSettings exists in the client's F12 config (Client/Plugin.cs).

A mismatched name is silently ignored by the client, so run this after renaming or adding a setting:
    python tools/check_config_keys.py
"""
import json
import re
import sys
from pathlib import Path

root = Path(__file__).resolve().parent.parent
plugin = (root / "Client" / "Plugin.cs").read_text(encoding="utf-8")
config_text = (root / "Server" / "config.json").read_text(encoding="utf-8")

consts = dict(re.findall(r'const string (\w+) = "([^"]+)";', plugin))
client = set()
for section, key in re.findall(r'Bind\((\w+|"[^"]+"), "([^"]+)"', plugin):
    client.add((section.strip('"') if section.startswith('"') else consts[section], key))
for name in re.findall(r'\("([^"]+)", new\[\] \{', plugin):
    client.add(("6. Per-grenade multipliers", name))

# BepInEx throws on these, and the plugin then stops loading halfway without any patch
bad = sorted((s, k) for s, k in client if set("=\n\t\\\"'[]") & set(s + k))
assert not bad, f"names BepInEx refuses: {bad}"

# sp-mod.com rejects the upload unless client and server both declare the GUID of the mod page, with the same version
guid = "com.iieuphoria.shrapnelfix"
server_code = (root / "Server" / "ShrapnelFixServer.cs").read_text(encoding="utf-8")
client_id = re.search(r'BepInPlugin\("([^"]+)", "[^"]+", "([^"]+)"\)', plugin).groups()
server_id = (re.search(r'ModGuid .*?= "([^"]+)"', server_code)[1], re.search(r' Version .*?= new\("([^"]+)"', server_code)[1])
assert client_id == server_id and client_id[0] == guid, f"GUID or version mismatch: client {client_id}, server {server_id}, page {guid}"

config = json.loads(re.sub(r"^\s*//.*$", "", config_text, flags=re.MULTILINE))
server = {(s, k) for s, values in config["ClientSettings"]["Values"].items() for k in values}

unknown = sorted(server - client)
for section, key in unknown:
    print(f"UNKNOWN in server config (client ignores it): [{section}] {key}")
for section, key in sorted(client - server):
    print(f"local only (not enforced): [{section}] {key}")

assert len(client) > 30, f"parsed only {len(client)} client settings, regexes are stale"
print(f"{len(server)} enforced, {len(client - server)} local-only, {len(unknown)} unknown")
sys.exit(1 if unknown else 0)
