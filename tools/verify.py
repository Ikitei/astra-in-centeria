"""Offline structural check. Run after make-astra-gi.sh from this repository."""
import hashlib
import json
from pathlib import Path
import xml.etree.ElementTree as ET
from zipfile import ZipFile
try:
    import tomllib
except ImportError:
    try:
        import tomli as tomllib
    except ImportError:
        from pip._vendor import tomli as tomllib

root = Path(__file__).resolve().parents[1]
def sha(data):
    return hashlib.sha256(data).hexdigest()

def files(archive):
    paths = [i.filename for i in archive.infolist() if not i.is_dir()]
    assert len(paths) == len(set(p.lower() for p in paths))
    assert all(not p.startswith("/") and ".." not in p.split("/") and "\\" not in p and ":" not in p for p in paths)
    assert archive.testzip() is None
    return set(paths)

project = ET.parse(root / "AstraCinderia.csproj")
manifest = "astra-gi.toml"
plugin = "BepInEx/plugins/AstraCinderia/"
sdk = project.findtext(".//AstraVersion")
version = project.findtext(".//Version")
identity = project.findtext(".//BepInExPluginGuid")
item = tomllib.loads((root / "astra-item.toml").read_text(encoding="utf8"))
assert not project.findtext(".//GameDir")
assert sdk == json.loads((root / "packages.lock.json").read_text())["dependencies"][".NETStandard,Version=v2.1"]["Astra.Unity.Sdk"]["resolved"]
with ZipFile(root / "astra-gi.zip") as bundle, ZipFile(root / "foundation/astra-gi.zip") as foundation:
    original = files(foundation)
    actual = files(bundle)
    assert actual == original | {"packs/moves.astrapack", plugin + "AstraCinderia.dll", plugin + "astra-item.json", "licenses/AstraCinderia-LICENSE.txt"}
    for file in original - {manifest}:
        assert foundation.read(file) == bundle.read(file), file
    assert bundle.read(manifest) == (root / manifest).read_bytes()
    assert bundle.read("licenses/AstraCinderia-LICENSE.txt") == (root / "LICENSE").read_bytes()
    for file in ("AstraCinderia.dll", "astra-item.json"):
        assert bundle.read(plugin + file) == (root / "bin/Release/netstandard2.1" / file).read_bytes()
    data = tomllib.loads(bundle.read(manifest).decode())
    runner = tomllib.loads(foundation.read(manifest).decode())
    marker = json.loads(bundle.read(plugin + "astra-item.json"))
    assert runner["integration"]["version"] == sdk
    assert data["integration"]["version"] == item["version"] == marker["version"] == version
    assert data["integration"]["id"] == item["id"] == marker["id"] == identity
    assert data["integration"]["capabilities"] == runner["integration"]["capabilities"]
    assert data["integration"]["mods"] == runner["integration"]["mods"]
    assert data["integration"]["loader"]["proxies"] == ["winhttp.dll"]
    assert data["target"]["steam_appid"] == marker["steam_appid"] == 3214610
    assert data["target"]["exe"] == "Cinderia.exe" and data["target"]["platforms"] == ["windows-x64"]
    assert data["launch"]["args"] == runner["launch"]["args"]
    assert data["files"] == runner["files"] + [{"from":"packs/moves.astrapack","to":"${astra_pack_inbox}/"}]
    import io, struct
    with ZipFile(io.BytesIO(bundle.read("packs/moves.astrapack"))) as moves:
        spec = tomllib.loads(moves.read("animpack.toml").decode())
        pack = spec["animpack"]
        assert pack["owner"] == "integration:"+identity and pack["games"] == [identity]
        assert pack["version"] == version and pack["uid"] == identity+"/moves"
        assert len(spec["clips"]) == len(spec["states"]) == 17
        assert files(moves) == {"animpack.toml","astrachar.json"} | {c["file"] for c in spec["clips"]}
        assert all((i.external_attr >> 16) & 0o170000 == 0o100000 for i in moves.infolist())
        assert moves.namelist()[-1] == "astrachar.json"
        content = data["integration"]["content"][0]
        assert content["path"]=="packs/moves.astrapack" and content["kind"]=="animations" and content["licence"]=="MIT"
        index = json.loads(moves.read("astrachar.json"))
        assert index["files"] == {k:dict(size=len(moves.read(k)),sha256="sha256:"+sha(moves.read(k))) for k in moves.namelist()[:-1]}
        for c in spec["clips"]:
            assert c["name"] in spec["parameters"] and c["name"] in spec["states"]
            raw = moves.read(c["file"])
            magic, v, size, n = struct.unpack_from("<4sIII",raw)
            assert (magic,v,size)==(b"glTF",2,len(raw))
            doc=json.loads(raw[20:20+n])
            assert len(doc["animations"][0]["channels"])==18
            assert doc["buffers"][0]["byteLength"]==len(raw)-28-n
            for view,acc in zip(doc["bufferViews"],doc["accessors"]):
                if acc["type"]!="VEC4": continue
                for q in struct.iter_unpack("<4f",raw[28+n+view["byteOffset"]:][:view["byteLength"]]):
                    assert abs(sum(x*x for x in q)-1)<1e-5
    for part in ("game_files", "config_writes"):
        assert data[part] == runner[part], part
    for entry in data["game_files"]:
        if "sha256" in entry:
            assert sha(bundle.read(entry["from"])) == entry["sha256"]
    assert b"enabled = false" in bundle.read("doorstop_config.ini")
    print(f"PASS {identity} {version}, SDK {sdk}, {len(actual)} files, all foundation files unchanged except manifest")
    print(sha((root / "astra-gi.zip").read_bytes()))
