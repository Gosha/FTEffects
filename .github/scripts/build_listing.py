"""Builds the VPM listing (index.json) and copies the landing page (.github/pages) from this repo's GitHub releases.

Every release carrying both package.json and <name>-<version>.zip becomes one version in the listing.
Run in GitHub Actions with GH_TOKEN set; writes into the output directory given as the first argument.
"""
import hashlib
import json
import os
import shutil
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

# Landing page ("Add to VCC") and the screenshot it shows.
shutil.copytree(os.path.join(".github", "pages"), out_dir, dirs_exist_ok=True)
screenshot = os.path.join("Documentation~", "screenshot.png")
if os.path.exists(screenshot):
    shutil.copy(screenshot, os.path.join(out_dir, "screenshot.png"))
