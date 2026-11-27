"""Re-score ALREADY-RECORDED runs with the new PRODUCT metric (no API calls). Reads the stored
raw VLM replies from eval_logs/*/<config>.json, re-parses + re-scores with verify_bench.score_case,
and prints strict-primary vs product accuracy side by side. Writes a rescored.json per run dir."""
import glob, json, os, sys
import server, verify_bench as vb

CASE_BY_NAME = {c["name"]: c for c in vb.CASES}


def rescore_rows(rows):
    out, agg = [], {}
    for r in rows:
        case = CASE_BY_NAME.get(r["case"])
        if case is None or not (r.get("raw") or "").strip():
            continue
        sc = vb.score_case(case, server.parse_json_response(r["raw"]))
        cfg = r.get("config") or r.get("path") or "run"
        a = agg.setdefault(cfg, {"n": 0, "strict": 0, "product": 0, "id_recall": 0})
        a["n"] += 1
        a["strict"] += bool(sc["primary_pass"])
        a["product"] += bool(sc["product_pass"])
        a["id_recall"] += bool(sc["id_recall"])
        out.append({"config": cfg, "case": r["case"], "rep": r.get("rep"),
                    "strict": sc["primary_pass"], "product": sc["product_pass"],
                    "id_recall": sc["id_recall"], "extra_ids": sc["extra_ids"],
                    "rep_ids": sc["rep_ids"], "gt_ids": sc["gt_ids"]})
    return out, agg


def main():
    run_dirs = sys.argv[1:] or sorted(glob.glob("eval_logs/accuracy_*")) + sorted(glob.glob("eval_logs/autosplit_*"))
    for d in run_dirs:
        if not os.path.isdir(d):
            continue
        rows = []
        for jf in glob.glob(os.path.join(d, "*.json")):
            if os.path.basename(jf) in ("manifest.json", "rescored.json"):
                continue
            data = json.load(open(jf, encoding="utf-8"))
            rows.extend(data.get("rows", []))
        if not rows:
            continue
        out, agg = rescore_rows(rows)
        print(f"\n=== {d}  ({len(out)} scored rows) ===")
        print(f"  {'config':22} {'n':>3} {'STRICT':>8} {'PRODUCT':>9} {'id_recall':>10}")
        tot = {"n": 0, "strict": 0, "product": 0, "id_recall": 0}
        for cfg, a in sorted(agg.items(), key=lambda kv: -kv[1]["product"] / max(1, kv[1]["n"])):
            for k in tot:
                tot[k] += a[k]
            print(f"  {cfg:22} {a['n']:>3} {a['strict']/a['n']*100:>6.0f}% "
                  f"{a['product']/a['n']*100:>7.0f}% {a['id_recall']/a['n']*100:>8.0f}%")
        print(f"  {'TOTAL':22} {tot['n']:>3} {tot['strict']/tot['n']*100:>6.0f}% "
              f"{tot['product']/tot['n']*100:>7.0f}% {tot['id_recall']/tot['n']*100:>8.0f}%")
        json.dump({"agg": agg, "rows": out}, open(os.path.join(d, "rescored.json"), "w", encoding="utf-8"),
                  ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
