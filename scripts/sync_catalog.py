"""Generate RoBIM Add-in Manager's catalog/modules.json from robim-package.json SSOT.

Modes:
  1. Workspace mode (local testing / offline):
       python scripts/sync_catalog.py --workspace-root .. --dry-run
  2. GitHub API mode (CI / automation):
       python scripts/sync_catalog.py --org RoBIM-tech --write

Preserves legacyAggregates (RoBIM-tech/RoBIM-CAD-Loader), repositoryPolicy, and repositoryMoves.
By default includes only channel == "stable" packages (TEST buttons remain on Manager self-discovery).
"""

from __future__ import annotations

import argparse
import base64
import json
import os
import sys
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

from validate_registration import validate_catalog

DEFAULT_CATALOG = Path(__file__).resolve().parents[1] / "catalog" / "modules.json"


def _load_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def _save_json(path: Path, data: dict[str, Any]) -> None:
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def _github_get_json(url: str, token: str | None) -> Any:
    headers = {
        "Accept": "application/vnd.github+json",
        "X-GitHub-Api-Version": "2022-11-28",
        "User-Agent": "RoBIM-Catalog-Sync",
    }
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def _github_fetch_repo_json(repo_full_name: str, rel_path: str, ref: str, token: str | None) -> dict[str, Any] | None:
    url = f"https://api.github.com/repos/{repo_full_name}/contents/{rel_path}?ref={ref}"
    try:
        payload = _github_get_json(url, token)
    except urllib.error.HTTPError as exc:
        if exc.code in (404, 403):
            return None
        raise
    content = payload.get("content")
    if not content:
        return None
    raw = base64.b64decode(content).decode("utf-8-sig")
    return json.loads(raw)


def _fetch_repos_from_github(org: str, topic: str, token: str | None) -> list[dict[str, str]]:
    repos: list[dict[str, str]] = []
    page = 1
    while True:
        url = f"https://api.github.com/orgs/{org}/repos?type=all&per_page=100&page={page}"
        batch = _github_get_json(url, token)
        if not batch:
            break
        for repo in batch:
            if repo.get("archived"):
                continue
            topics = [t.lower() for t in (repo.get("topics") or [])]
            if topic.lower() not in topics:
                continue
            repos.append({
                "repository": repo["full_name"],
                "branch": repo.get("default_branch") or "main",
            })
        if len(batch) < 100:
            break
        page += 1
    return sorted(repos, key=lambda r: r["repository"].lower())


def _resolve_command_ids(
    pkg: dict[str, Any],
    read_json_fn,
) -> tuple[str | None, str | None]:
    module_id = pkg.get("moduleId")
    command_id = pkg.get("commandId")
    if module_id and command_id:
        return module_id, command_id

    host = pkg.get("host")
    if host == "revit":
        for candidate in ("package/robim-module.json", "robim-module.json"):
            data = read_json_fn(candidate)
            if data and data.get("id") and data.get("commands"):
                return data["id"], data["commands"][0]["id"]
    elif host == "autocad":
        for candidate in ("package/robim-cad.json",):
            data = read_json_fn(candidate)
            if data and data.get("modules"):
                mod = data["modules"][0]
                if mod.get("id") and mod.get("actions"):
                    return mod["id"], mod["actions"][0]["id"]
    return None, None


def _build_entry(
    repo_full_name: str,
    branch: str,
    descriptor: dict[str, Any],
    include_test: bool,
    read_json_fn,
) -> tuple[dict[str, Any], list[dict[str, str]]] | None:
    packages = descriptor.get("packages") or []
    if len(packages) != 1:
        return None

    pkg = dict(packages[0])
    host = pkg.get("host")
    channel = (pkg.get("channel") or "test").lower()
    if host not in ("revit", "autocad") or pkg.get("distribution") != "release":
        return None
    if not include_test and channel != "stable":
        return None

    module_id, command_id = _resolve_command_ids(pkg, read_json_fn)
    if not module_id or not command_id:
        return None

    # Keep package entry normalized to the central catalog contract.
    pkg.setdefault("moduleId", module_id)
    pkg.setdefault("commandId", command_id)

    repo_entry = {
        "repository": repo_full_name,
        "branch": branch,
        "role": "button",
        "recognition": "RoBIM CAD 버튼" if host == "autocad" else "RoBIM 중앙 등록",
        "packages": [pkg],
    }
    cmd_entry = {
        "repository": repo_full_name,
        "packageId": pkg["id"],
        "moduleId": module_id,
        "commandId": command_id,
        "host": host,
    }
    return repo_entry, [cmd_entry]


def generate_catalog(
    existing_catalog: dict[str, Any],
    sources: list[tuple[str, str, Any]],
    include_test: bool = False,
) -> dict[str, Any]:
    """Build a normalized, validated catalog preserving legacy aggregates and moves."""
    policy = existing_catalog.get("repositoryPolicy") or {"default": "one-button-per-repository", "legacyAggregates": []}
    legacy_set = {name.lower() for name in policy.get("legacyAggregates", [])}

    preserved_repos = [
        r for r in existing_catalog.get("repositories", [])
        if r["repository"].lower() in legacy_set
    ]
    preserved_cmds = [
        c for c in existing_catalog.get("commands", [])
        if c["repository"].lower() in legacy_set
    ]

    repositories: list[dict[str, Any]] = list(preserved_repos)
    commands: list[dict[str, Any]] = list(preserved_cmds)
    seen_repos = {r["repository"].lower() for r in repositories}
    seen_cmds = {(c["host"], c["moduleId"], c["commandId"]) for c in commands}

    for repo_full_name, branch, read_json_fn in sources:
        if repo_full_name.lower() in seen_repos:
            continue
        descriptor = read_json_fn("robim-package.json")
        if not descriptor:
            continue

        built = _build_entry(repo_full_name, branch, descriptor, include_test, read_json_fn)
        if not built:
            continue
        repo_entry, cmd_entries = built

        # Skip conflicting command IDs loudly rather than silently overwriting.
        conflict = next(
            (c for c in cmd_entries if (c["host"], c["moduleId"], c["commandId"]) in seen_cmds),
            None,
        )
        if conflict:
            raise ValueError(
                f"Duplicate command ID detected for {repo_full_name}: "
                f"{conflict['host']}/{conflict['moduleId']}/{conflict['commandId']}"
            )

        repositories.append(repo_entry)
        commands.extend(cmd_entries)
        seen_repos.add(repo_full_name.lower())
        for c in cmd_entries:
            seen_cmds.add((c["host"], c["moduleId"], c["commandId"]))

    new_catalog = {
        "schemaVersion": 1,
        "repositories": repositories,
        "commands": commands,
        "repositoryPolicy": policy,
        "repositoryMoves": existing_catalog.get("repositoryMoves", []),
    }
    validate_catalog(new_catalog)
    return new_catalog


def _collect_local_sources(workspace_root: Path, org: str) -> list[tuple[str, str, Any]]:
    sources: list[tuple[str, str, Any]] = []
    for child in sorted(workspace_root.iterdir(), key=lambda p: p.name.lower()):
        if not child.is_dir():
            continue
        pkg_file = child / "robim-package.json"
        if not pkg_file.is_file():
            continue
        repo_full_name = f"{org}/{child.name}"

        def _make_reader(base: Path):
            def _reader(rel_path: str) -> dict[str, Any] | None:
                target = base / rel_path
                return _load_json(target) if target.is_file() else None
            return _reader

        sources.append((repo_full_name, "main", _make_reader(child)))
    return sources


def _collect_github_sources(org: str, topic: str, token: str | None) -> list[tuple[str, str, Any]]:
    repos = _fetch_repos_from_github(org, topic, token)
    sources: list[tuple[str, str, Any]] = []
    for info in repos:
        full_name = info["repository"]
        branch = info["branch"]

        def _make_reader(name: str, ref: str):
            def _reader(rel_path: str) -> dict[str, Any] | None:
                return _github_fetch_repo_json(name, rel_path, ref, token)
            return _reader

        sources.append((full_name, branch, _make_reader(full_name, branch)))
    return sources


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--catalog", type=Path, default=DEFAULT_CATALOG)
    parser.add_argument("--org", default="RoBIM-tech")
    parser.add_argument("--topic", default="robim-addon")
    parser.add_argument("--workspace-root", type=Path, help="Read sibling local repos instead of GitHub API")
    parser.add_argument("--include-test", action="store_true", help="Include test-channel packages as well as stable")
    parser.add_argument("--write", action="store_true", help="Write the updated catalog to disk")
    parser.add_argument("--dry-run", action="store_true", help="Print summary without modifying catalog")
    args = parser.parse_args()

    existing = _load_json(args.catalog) if args.catalog.is_file() else {"schemaVersion": 1, "repositories": [], "commands": []}

    if args.workspace_root:
        sources = _collect_local_sources(args.workspace_root.resolve(), args.org)
    else:
        token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
        sources = _collect_github_sources(args.org, args.topic, token)

    updated = generate_catalog(existing, sources, include_test=args.include_test)

    old_repos = {r["repository"] for r in existing.get("repositories", [])}
    new_repos = {r["repository"] for r in updated["repositories"]}
    added = sorted(new_repos - old_repos)
    removed = sorted(old_repos - new_repos)

    print(f"Scanned sources: {len(sources)}")
    print(f"Catalog repositories: {len(existing.get('repositories', []))} -> {len(updated['repositories'])}")
    if added:
        print("Added:", ", ".join(added))
    if removed:
        print("Removed:", ", ".join(removed))

    if args.write and not args.dry_run:
        _save_json(args.catalog, updated)
        print(f"Wrote {args.catalog}")
    else:
        print("Dry-run complete; catalog file unchanged.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
