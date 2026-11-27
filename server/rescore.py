"""Re-score saved bench runs with the CURRENT scorer (piece + primary-fault, tolerant),
without new API calls. Reads vb_*.json (each row has the raw model reply);
past runs are kept in eval_logs/bench_results/."""
import json, sys
import server, verify_bench as vb

CASE_BY_NAME = {c["name"]: c for c in vb.CASES}

for path in sys.argv[1:]:
    d = json.load(open(path, encoding="utf-8"))
    rows = d.get("rows", d if isinstance(d, list) else [])
    per_primary, per_id = {}, {}
    for r in rows:
        name = r["case"]
        sc = vb.score_case(CASE_BY_NAME[name], server.parse_json_response(r["raw"]))
        per_primary.setdefault(name, []).append(sc["primary_pass"])
        per_id.setdefault(name, []).append(sc["id_set_ok"])
    n = sum(len(v) for v in per_primary.values())
    prim = sum(sum(v) for v in per_primary.values())
    idok = sum(sum(v) for v in per_id.values())
    print(f"\n=== {path} (n={n}) ===")
    print(f"  PRIMARY-fault accuracy = {prim/n*100:4.1f}%   ID-set accuracy = {idok/n*100:4.1f}%")
    print("  per-case primary:", {k: round(sum(v)/len(v),2) for k,v in per_primary.items()})
    print("  per-case id-set :", {k: round(sum(v)/len(v),2) for k,v in per_id.items()})
