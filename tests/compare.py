"""Compare the desktop engine with the original Python formulas on bundled data."""
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
import itrf


def main():
    ssc = itrf.FOLDER / f"{itrf.catalog_frame()}_GNSS.SSC.txt"
    codes = sorted({line[32:36] for line in ssc.read_text("ascii").splitlines()
                    if line[26:30] == "GNSS"})
    cases = [(code, "2026-12-16", True, None) for code in codes]
    for code, date in [
        ("TSKB", "2011-03-11"), ("TSKB", "2011-03-12"),
        ("TSKB", "2024-01-01"), ("TSKB", "2024-01-02"),
        ("TSKB", "2026-12-16"), ("NVSK", "2016-03-16"),
        ("NOVM", "2022-11-26"), ("NOVM", "2022-11-27"),
        ("NVSK", "2020-01-01"), ("OPMT", "2024-02-29"),
        ("GRAC", "2005-01-01"), ("AREQ", "2025-01-01"),
    ]:
        cases.extend((code, date, psd, model)
                     for psd in (False, True) for model in (None, "CM", "CF"))
    data = "".join(f"{c} {d} {int(p)} {m or '-'}\n" for c, d, p, m in cases)
    run = subprocess.run([ROOT / "build/Check.exe", itrf.FOLDER], input=data, text=True,
                         stdout=subprocess.PIPE, check=True)
    lines = run.stdout.splitlines()
    assert len(lines) == len(cases)
    errors = 0
    worst = 0
    for case, line in zip(cases, lines):
        code, date, psd, model = case
        try:
            xyz = itrf.calculate(code, date, psd=psd, seasonal=model)
            v = itrf.select_solution(code, itrf.parse_date(date)).velocity
        except ValueError:
            assert line == "error", (case, line)
            errors += 1
            continue
        assert line != "error", case
        values = tuple(map(float, line.split()))
        assert values[3:] == v, (case, v, values)
        diff = max(abs(a - b) for a, b in zip(xyz, values))
        assert diff < 1e-8, (case, diff)
        worst = max(worst, diff)
    print(f"{len(cases)} cases, {errors} matching rejections, maximum difference {worst:.3g} m")


if __name__ == "__main__":
    main()
