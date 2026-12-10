"""Builds the VPM listing (index.json) and a small landing page from this repo's GitHub releases.

Every release carrying both package.json and <name>-<version>.zip becomes one version in the listing.
Run in GitHub Actions with GH_TOKEN set; writes into the output directory given as the first argument.
"""
import hashlib
import json
import os
import subprocess
import sys
import urllib.request

out_dir = sys.argv[1]
repo = os.environ["GITHUB_REPOSITORY"]
owner, name = repo.split("/")
pages_url = f"https://{owner.lower()}.github.io/{name}"
listing_url = f"{pages_url}/index.json"

with open("package.json", encoding="utf-8") as f:
    current = json.load(f)


def gh_api(path):
    return json.loads(subprocess.check_output(["gh", "api", "--paginate", "--slurp", path]))


def download(asset):
    # The API asset URL works for private and public repos (browser URLs 404 on private ones with a token).
    req = urllib.request.Request(asset["url"], headers={
        "Authorization": f"Bearer {os.environ['GH_TOKEN']}",
        "Accept": "application/octet-stream",
    })
    with urllib.request.urlopen(req) as r:
        return r.read()


versions = {}
for page in gh_api(f"repos/{repo}/releases"):
    for release in page:
        if release["draft"]:
            continue
        assets = {a["name"]: a for a in release["assets"]}
        if "package.json" not in assets:
            continue
        manifest = json.loads(download(assets["package.json"]))
        zip_name = f"{manifest['name']}-{manifest['version']}.zip"
        if zip_name not in assets:
            continue
        zip_url = assets[zip_name]["browser_download_url"]
        manifest["url"] = zip_url
        manifest["zipSHA256"] = hashlib.sha256(download(assets[zip_name])).hexdigest()
        versions[manifest["version"]] = manifest
        print(f"listed {manifest['name']} {manifest['version']}")

listing = {
    "name": f"{current['author']['name']}'s packages",
    "id": f"{current['name']}.vpm",
    "url": listing_url,
    "author": current["author"]["name"],
    "packages": {current["name"]: {"versions": versions}},
}

os.makedirs(out_dir, exist_ok=True)
with open(os.path.join(out_dir, "index.json"), "w", encoding="utf-8") as f:
    json.dump(listing, f, indent=2, ensure_ascii=False)

with open(os.path.join(out_dir, "index.html"), "w", encoding="utf-8") as f:
    f.write(f"""<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8"><title>{current['displayName']}</title>
<style>body{{font-family:system-ui,sans-serif;max-width:40rem;margin:3rem auto;padding:0 1rem;line-height:1.5}}
code{{background:#eee;padding:.1rem .3rem;border-radius:3px}}</style></head>
<body><h1>{current['displayName']}</h1><p>{current.get('description', '')}</p>
<p><a href="vcc://vpm/addRepo?url={listing_url}">Add to VCC / ALCOM</a>, or add this listing URL manually:<br>
<code>{listing_url}</code></p>
<p><a href="https://github.com/{repo}">Source on GitHub</a></p></body></html>
""")
