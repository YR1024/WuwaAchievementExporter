#!/usr/bin/env python3
"""Build the local WuWa achievement manager from a catalog and local progress.

Inputs are deliberately local: the captured response, the game's extracted
achievement/config databases, and a saved WuWa Tracker achievement data page.
The generated site has no network dependency and keeps account data on disk.
"""

from __future__ import annotations

import argparse
import json
import re
import shutil
import sqlite3
from datetime import datetime, timezone
from pathlib import Path
from typing import Any


ROOT = Path(__file__).resolve().parents[2]
DEFAULT_CAPTURE = (
    ROOT
    / "artifacts"
    / "WuwaAchievementYae-3.6-StackCapture"
    / "captures"
    / "20260821-150001-achievements-3.6.json"
)
DEFAULT_CONFIG_DB = (
    ROOT
    / "work"
    / "achievement-data-3.6"
    / "Client"
    / "Content"
    / "Aki"
    / "ConfigDB"
    / "db_achievement.db"
)
DEFAULT_LANG_DB = (
    ROOT
    / "work"
    / "achievement-data-3.6"
    / "Client"
    / "Content"
    / "Aki"
    / "ConfigDB"
    / "zh-Hans"
    / "lang_multi_text.db"
)
DEFAULT_TRACKER_RSC = (
    ROOT / "work" / "research" / "wuwatracker-web" / "rsc-decoded.txt"
)
DEFAULT_MOEALKYNE_CATALOG = (
    ROOT / "work" / "research" / "moealkyne" / "achievements.json"
)
DEFAULT_OUTPUT = ROOT / "artifacts" / "WuwaAchievementManager-3.6"


def read_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def load_tracker_data(path: Path) -> tuple[list[dict[str, Any]], list[list[int]]]:
    if path.suffix == ".json":
        snapshot = read_json(path)
        return snapshot["groups"], snapshot["variantPairs"]
    text = path.read_text(encoding="utf-8")
    groups_line = next(line for line in text.splitlines() if line.startswith("18:"))
    variants_line = next(line for line in text.splitlines() if line.startswith("19:"))
    groups = json.loads(groups_line[3:])
    variants = json.loads(variants_line[3:])
    return groups, variants


def extract_text_keys(blob: bytes) -> list[str]:
    return [
        item.decode("ascii")
        for item in re.findall(
            rb"Achievement(?:Category|Group)?_[0-9]+_(?:Name|Desc)", blob
        )
    ]


def unix_to_iso(value: int) -> str | None:
    if not value:
        return None
    return datetime.fromtimestamp(value, timezone.utc).astimezone().isoformat(timespec="seconds")


def normalize_zh(value: str) -> str:
    return re.sub(r"[\s·・•—–－_「」『』【】\[\]（）()，,。.!！?？:：;；'\"“”‘’]", "", value).lower()


def attach_moealkyne_mappings(
    groups: list[dict[str, Any]],
    variant_pairs: list[list[int]],
    catalog_path: Path,
) -> list[dict[str, Any]]:
    snapshot = read_json(catalog_path)
    remote_items = list(snapshot.get("achievements") or [])
    local_items = [item for group in groups for item in group["achievements"]]
    local_by_id = {int(item["id"]): item for item in local_items}
    remote_by_name: dict[str, list[dict[str, Any]]] = {}
    remote_by_both: dict[tuple[str, str], list[dict[str, Any]]] = {}
    remote_by_serial = {str(item["serial_number"]): item for item in remote_items}

    for item in remote_items:
        name_key = normalize_zh(str(item["name"]))
        desc_key = normalize_zh(str(item.get("description") or ""))
        remote_by_name.setdefault(name_key, []).append(item)
        remote_by_both.setdefault((name_key, desc_key), []).append(item)

    name_aliases = {normalize_zh("登峰造极境"): normalize_zh("登封造极境")}
    mapped_serials: set[str] = set()

    for item in local_items:
        name_key = name_aliases.get(normalize_zh(str(item["name"])), normalize_zh(str(item["name"])))
        desc_key = normalize_zh(str(item.get("description") or ""))
        matches = remote_by_both.get((name_key, desc_key), [])
        if len(matches) != 1:
            matches = remote_by_name.get(name_key, [])
        if len(matches) == 1:
            remote = matches[0]
            item["moealkyne"] = {
                "name": str(remote["name"]),
                "serialNumber": str(remote["serial_number"]),
            }
            mapped_serials.add(str(remote["serial_number"]))

    for pair in variant_pairs:
        local_pair = [local_by_id[int(value)] for value in pair]
        pair_names = {normalize_zh(str(item["name"])) for item in local_pair}
        candidates = []
        for remote in remote_items:
            remote_names = {
                normalize_zh(part)
                for part in str(remote["name"]).split("/")
                if part.strip()
            }
            if remote_names == pair_names:
                candidates.append(remote)
        if len(candidates) != 1:
            raise ValueError(f"无法唯一映射泰缇斯互斥组合：{pair}")
        remote = candidates[0]
        for item in local_pair:
            item["moealkyne"] = {
                "name": str(remote["name"]),
                "serialNumber": str(remote["serial_number"]),
            }
        mapped_serials.add(str(remote["serial_number"]))

    missing = [int(item["id"]) for item in local_items if not item.get("moealkyne")]
    if missing:
        raise ValueError(f"泰缇斯映射缺失：{missing[:20]}")
    if len(remote_items) != len(mapped_serials):
        unused = sorted(set(remote_by_serial) - mapped_serials)
        raise ValueError(
            f"泰缇斯目录未完全覆盖：remote={len(remote_items)}, mapped={len(mapped_serials)}, unused={unused[:20]}"
        )
    return remote_items


def make_moealkyne_progress(groups: list[dict[str, Any]]) -> list[dict[str, Any]]:
    output: list[dict[str, Any]] = []
    seen_serials: set[str] = set()
    for group in groups:
        for item in group["achievements"]:
            if not item["completed"]:
                continue
            mapping = item["moealkyne"]
            serial = str(mapping["serialNumber"])
            if serial in seen_serials:
                continue
            seen_serials.add(serial)
            output.append(
                {
                    "name": str(mapping["name"]),
                    "serial_number": serial,
                    "is_completed": True,
                    "completed_at": item["finishTimeLocal"],
                }
            )
    return output


def load_catalog_overlay(baseline_path, serial_map_path, remote_path, tracker_groups, variant_pairs, version):
    """Resolve new metadata without treating the old ConfigDB as a new game snapshot."""
    baseline = read_json(baseline_path)
    groups = {group["id"]: group for group in baseline["groups"]}
    categories = {category["id"]: category["name"] for category in baseline["categories"]}
    existing = {item["trackerId"]: item for group in groups.values() for item in group["achievements"]}
    serial_map = {int(k): v for k, v in read_json(serial_map_path).items()}
    remote_rows = read_json(remote_path)["achievements"]
    remote = {row["serial_number"]: row for row in remote_rows}
    if len(remote) != len(remote_rows):
        raise ValueError("泰缇斯目录序号重复")
    if baseline["variantPairs"] != variant_pairs:
        raise ValueError("互斥分支已变动，增量目录需要重新审核")
    incoming = {item["trackerId"]: (int(group["gid"]), item)
                for group in tracker_groups for item in group["achievements"]}
    if (len(incoming) != sum(len(group["achievements"]) for group in tracker_groups)
            or set(groups) != {int(group["gid"]) for group in tracker_groups}
            or not existing.keys() <= incoming.keys()):
        raise ValueError("公开目录出现重复 ID、分组变化或旧 ID 移除")
    added = incoming.keys() - existing.keys()
    if serial_map.keys() != added or any(incoming[i][1]["versionNumber"] != version for i in added):
        raise ValueError(f"新增 ID 映射与 {version} 目录不一致")
    old_serials = {item["moealkyne"]["serialNumber"] for item in existing.values()}
    if (not old_serials <= remote.keys() or len(set(serial_map.values())) != len(added)
            or set(serial_map.values()) != remote.keys() - old_serials):
        raise ValueError("新增泰缇斯序号与审核后的映射不一致")
    items = {}
    for tracker_id, (group_id, item) in incoming.items():
        if tracker_id in existing:
            entry = existing[tracker_id]
            serial = entry["moealkyne"]["serialNumber"]
            if group_id != entry["groupId"] or remote[serial]["name"] != entry["moealkyne"]["name"]:
                raise ValueError(f"旧成就分组或泰缇斯名称已变动：{tracker_id}")
            name, description = entry["name"], entry["description"]
        else:
            serial = serial_map[tracker_id]
            name, description = remote[serial]["name"], remote[serial]["description"]
            if not name or not description:
                raise ValueError(f"新增成就缺少中文：{tracker_id}")
        items[item["gid"]] = (name, description, {"name": remote[serial]["name"], "serialNumber": serial})
    return groups, categories, items, remote_rows


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--capture", type=Path, default=DEFAULT_CAPTURE)
    parser.add_argument("--config-db", type=Path, default=DEFAULT_CONFIG_DB)
    parser.add_argument("--lang-db", type=Path, default=DEFAULT_LANG_DB)
    parser.add_argument("--tracker-rsc", type=Path, default=DEFAULT_TRACKER_RSC)
    parser.add_argument(
        "--moealkyne-catalog", type=Path, default=DEFAULT_MOEALKYNE_CATALOG
    )
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--game-version", default="3.6", choices=["3.6", "3.7", "3.8"])
    parser.add_argument("--id-aliases", type=Path)
    parser.add_argument("--catalog-baseline", type=Path)
    parser.add_argument("--serial-map", type=Path)
    args = parser.parse_args()
    if args.game_version == "3.8" and not (args.catalog_baseline and args.serial_map):
        parser.error("3.8 需要提供已审核的公开目录映射及旧版目录基线")
    if bool(args.catalog_baseline) != bool(args.serial_map):
        parser.error("--catalog-baseline 与 --serial-map 必须一起指定")

    capture = read_json(args.capture)
    response = capture["AchievementInfoResponse"]
    captured_entries = [
        entry
        for group in response["achievement_group_info_list"]
        for entry in group["achievement_entry_list"]
    ]
    captured_by_id = {int(item["id"]): item for item in captured_entries}

    tracker_groups, variant_pairs = load_tracker_data(args.tracker_rsc)
    id_aliases = {int(k): int(v) for k, v in read_json(args.id_aliases).items()} if args.id_aliases else {}
    # Explicitly reviewed aliases preserve the external catalog's ID while
    # using the current server ID locally. Never match arbitrary records by name.
    for group in tracker_groups:
        for item in group["achievements"]:
            tracker_id = int(item["gid"])
            item["trackerId"] = tracker_id
            item["gid"] = id_aliases.get(tracker_id, tracker_id)
    for old, current in id_aliases.items():
        if current not in captured_by_id and old in captured_by_id:
            captured_by_id[current] = captured_by_id[old]
        captured_by_id.pop(old, None)
    tracker_achievement_ids = {
        int(item["gid"])
        for group in tracker_groups
        for item in group["achievements"]
    }
    variant_by_id: dict[int, list[int]] = {}
    for pair in variant_pairs:
        normalized = [int(value) for value in pair]
        for achievement_id in normalized:
            variant_by_id[achievement_id] = normalized

    if args.catalog_baseline:
        base_groups, base_categories, overlay_items, remote_overlay = load_catalog_overlay(
            args.catalog_baseline, args.serial_map, args.moealkyne_catalog, tracker_groups, variant_pairs, args.game_version)
    else:
        config = sqlite3.connect(args.config_db.resolve().as_uri() + "?mode=ro", uri=True)
        language = sqlite3.connect(args.lang_db.resolve().as_uri() + "?mode=ro", uri=True)
        language.row_factory = sqlite3.Row

    def localized(key: str | None, fallback: str) -> str:
        if not key:
            return fallback
        row = language.execute(
            "SELECT Content FROM MultiText WHERE Id = ?", (key,)
        ).fetchone()
        return str(row["Content"]) if row and row["Content"] else fallback

    def config_keys(table: str, item_id: int) -> list[str]:
        row = config.execute(
            f"SELECT BinData FROM {table} WHERE Id = ?", (item_id,)
        ).fetchone()
        return extract_text_keys(row[0]) if row else []

    result_groups: list[dict[str, Any]] = []
    public_completed_ids: list[int] = []

    for tracker_group in tracker_groups:
        group_id = int(tracker_group["gid"])
        if args.catalog_baseline:
            category_id, group_name = base_groups[group_id]["categoryId"], base_groups[group_id]["name"]
        else:
            group_config = config.execute(
                "SELECT Category FROM achievementgroup WHERE Id = ?", (group_id,)
            ).fetchone()
            if not group_config:
                raise ValueError(f"游戏数据库缺少成就合集：{group_id}")
            category_id = int(group_config[0])
            group_keys = config_keys("achievementgroup", group_id)
            group_name_key = next((key for key in group_keys if key.endswith("_Name")), None)
            group_name = localized(group_name_key, str(tracker_group["name"]))
        achievements: list[dict[str, Any]] = []

        for tracker_item in tracker_group["achievements"]:
            achievement_id = int(tracker_item["gid"])
            state = captured_by_id.get(achievement_id, {})
            progress = state.get("progress") or {}
            mapping = {}
            if args.catalog_baseline:
                name, description, moealkyne = overlay_items[achievement_id]
                mapping = {"moealkyne": moealkyne}
            else:
                keys = config_keys("achievement", achievement_id)
                name_key = next((key for key in keys if key.endswith("_Name")), None)
                desc_key = next((key for key in keys if key.endswith("_Desc")), None)
                name = localized(name_key, str(tracker_item["name"]))
                description = localized(desc_key, str(tracker_item["description"]))
            finish_time = int(state.get("finish_time") or 0)
            completed = finish_time > 0
            if completed:
                public_completed_ids.append(achievement_id)

            achievements.append(
                {
                    "id": achievement_id,
                    "trackerId": int(tracker_item["trackerId"]),
                    "groupId": group_id,
                    "name": name,
                    "description": description,
                    "nameEn": tracker_item["name"],
                    "descriptionEn": tracker_item["description"],
                    "reward": int(tracker_item.get("reward") or 0),
                    "hidden": bool(tracker_item.get("hidden")),
                    "version": str(tracker_item.get("versionNumber") or ""),
                    "completed": completed,
                    "claimed": bool(state.get("is_receive")),
                    "finishTime": finish_time or None,
                    "finishTimeLocal": unix_to_iso(finish_time),
                    "progress": {
                        "current": int(progress.get("cur_progress") or 0),
                        "total": int(progress.get("total_progress") or 0),
                    },
                    "variantIds": variant_by_id.get(achievement_id),
                    **mapping,
                }
            )

        result_groups.append(
            {
                "id": group_id,
                "categoryId": category_id,
                "name": group_name,
                "nameEn": tracker_group["name"],
                "icon": tracker_group.get("iconSrc"),
                "achievements": achievements,
            }
        )

    category_ids = sorted({int(group["categoryId"]) for group in result_groups})
    result_categories: list[dict[str, Any]] = []
    for category_id in category_ids:
        if args.catalog_baseline:
            category_name = base_categories[category_id]
        else:
            category_keys = config_keys("achievementcategory", category_id)
            category_name_key = next((key for key in category_keys if key.endswith("_Name")), None)
            if not category_name_key:
                raise ValueError(f"游戏数据库缺少成就分类名称：{category_id}")
            category_name = localized(category_name_key, f"分类 {category_id}")
        result_categories.append(
            {
                "id": category_id,
                "name": category_name,
                "groupIds": [
                    int(group["id"])
                    for group in result_groups
                    if int(group["categoryId"]) == category_id
                ],
            }
        )

    public_completed_ids = list(dict.fromkeys(public_completed_ids))
    internal_ids = sorted(set(captured_by_id) - tracker_achievement_ids)
    internal_completed_ids = [
        item_id
        for item_id in internal_ids
        if int(captured_by_id[item_id].get("finish_time") or 0) > 0
    ]
    public_claimed = sum(
        1
        for item_id in tracker_achievement_ids
        if captured_by_id.get(item_id, {}).get("is_receive") is True
    )
    public_total_records = len(tracker_achievement_ids)
    official_total = public_total_records - len(variant_pairs)
    remote_moealkyne_items = remote_overlay if args.catalog_baseline else attach_moealkyne_mappings(
        result_groups, variant_pairs, args.moealkyne_catalog
    )
    if len(remote_moealkyne_items) != official_total:
        raise ValueError(
            f"泰缇斯目录口径不符：remote={len(remote_moealkyne_items)}, official={official_total}"
        )
    moealkyne_progress = make_moealkyne_progress(result_groups)

    dataset = {
        "schema": "wuwa-achievement-manager/1",
        "gameVersion": args.game_version,
        "idAliases": {str(old): current for old, current in id_aliases.items()},
        "generatedAt": datetime.now(timezone.utc).isoformat(timespec="seconds"),
        "sourceCapture": args.capture.name,
        "summary": {
            "serverRecords": len(captured_entries),
            "publicAchievementIds": public_total_records,
            "exclusiveVariantPairs": len(variant_pairs),
            "officialCount": official_total,
            "internalRecords": len(internal_ids),
            "completed": len(public_completed_ids),
            "claimed": public_claimed,
            "rawCompletedRecords": sum(
                int(item.get("finish_time") or 0) > 0 for item in captured_entries
            ),
            "internalCompletedRecords": len(internal_completed_ids),
            "responseFinishedAchievementNum": int(
                response.get("finished_achievement_num") or 0
            ),
            "earnedStars": int(response.get("achievement_finished_star") or 0),
        },
        "variantPairs": variant_pairs,
        "categories": result_categories,
        "groups": result_groups,
        "internalRecordIds": internal_ids,
        "sources": {
            "officialWiki": "https://wiki.kurobbs.com/mc/item/1220879855033786368",
            "wuwaTracker": "https://wuwatracker.com/zh-CN/achievements",
            "moealkyne": "https://www.moealkyne.top/achievements",
        },
    }

    args.output.mkdir(parents=True, exist_ok=True)
    data_dir = args.output / "data"
    data_dir.mkdir(exist_ok=True)
    readable_path = data_dir / "achievements-readable-zh-CN.json"
    readable_path.write_text(
        json.dumps(dataset, ensure_ascii=False, indent=2), encoding="utf-8"
    )
    export_stem = args.capture.stem.removesuffix(f"-achievements-{args.game_version}")
    tracker_path = data_dir / f"{export_stem}-wuwatracker-achievements.json"
    tracker_id_by_local = {int(i["id"]): int(i["trackerId"]) for g in result_groups for i in g["achievements"]}
    tracker_path.write_text(
        json.dumps([tracker_id_by_local[i] for i in public_completed_ids], ensure_ascii=False, indent=2), encoding="utf-8"
    )
    moealkyne_path = data_dir / f"{export_stem}-moealkyne-progress.json"
    moealkyne_path.write_text(
        json.dumps(moealkyne_progress, ensure_ascii=False, indent=2), encoding="utf-8"
    )
    (data_dir / "data.js").write_text(
        "window.__WUWA_ACHIEVEMENT_DATA__ = "
        + json.dumps(dataset, ensure_ascii=False, separators=(",", ":"))
        + ";\n",
        encoding="utf-8",
    )
    shutil.copy2(args.capture, data_dir / "original-capture.json")

    template_dir = Path(__file__).resolve().parent / "web"
    for name in ("index.html", "app.css", "app.js"):
        shutil.copy2(template_dir / name, args.output / name)
    shutil.copy2(template_dir / "latest-capture.js", data_dir / "latest-capture.js")

    summary = dataset["summary"]
    print(
        json.dumps(
            {
                "output": str(args.output),
                "serverRecords": summary["serverRecords"],
                "publicAchievementIds": summary["publicAchievementIds"],
                "variantPairs": summary["exclusiveVariantPairs"],
                "categories": len(result_categories),
                "officialCount": summary["officialCount"],
                "internalRecords": summary["internalRecords"],
                "completed": summary["completed"],
                "trackerImport": str(tracker_path),
                "moealkyneImport": str(moealkyne_path),
                "moealkyneCompleted": len(moealkyne_progress),
            },
            ensure_ascii=False,
            indent=2,
        )
    )


if __name__ == "__main__":
    main()
