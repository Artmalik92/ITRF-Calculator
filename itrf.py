# Запуск из консоли (Python 3, без дополнительных библиотек)
# Файлы каталогов находятся в подпапке Catalogs рядом со скриптом.
# python3 itrf.py                         # ввод по подсказкам
# python3 itrf.py --help                  # справка
# python3 itrf.py NOVM 16-12-2026         # календарная дата
# python3 itrf.py NOVM 2026 350           # тот же день в формате ГГГГ DOY
#
# Скорости учитываются всегда. По умолчанию постсейсмические поправки (PSD)
# включены при наличии модели, сезонные смещения выключены.
# python3 itrf.py TSKB 2026 350 --linear-only            # только линейное движение
# python3 itrf.py TSKB 2026 350 --psd                    # включить PSD явно
# python3 itrf.py TSKB 2026 350 --no-psd                 # отключить PSD
# python3 itrf.py TSKB 2026 350 --seasonal CM            # PSD и сезонные смещения CM
# python3 itrf.py TSKB 2026 350 --no-psd --seasonal CF   # сезонные смещения CF без PSD
# CM — центр масс, CF — центр фигуры. Старый флаг --linear равнозначен --linear-only.

import argparse
import re
import sys
from calendar import isleap
from dataclasses import dataclass
from datetime import datetime, timedelta
from math import tau, atan2, cos, sin, hypot, log1p, expm1, sqrt
from pathlib import Path

FOLDER = Path(__file__).resolve().parent / "Catalogs"
EPOCH = datetime(2020, 1, 1)
YEAR = timedelta(days=365.25)


def catalog_frame():
    files = list(FOLDER.glob("ITRF2020*_GNSS.SSC.txt"))
    if len(files) != 1:
        raise ValueError("В Catalogs нужен один файл ITRF2020*_GNSS.SSC.txt.")
    with files[0].open(encoding="ascii") as file:
        header = file.readline().split()
    frame = files[0].name.split("_")[0]
    if (not re.fullmatch(r"ITRF2020(-u[0-9]{4})?", frame)
            or header[:6] != [frame, "STATION", "POSITIONS", "AT", "EPOCH", "2020.0"]):
        raise ValueError(f"Проверьте реализацию и эпоху в {files[0].name}.")
    return frame


def parse_date(date):
    """Календарная дата или год и номер дня. Время — 00:00 UTC."""
    date = date.strip()
    if not re.fullmatch(r"[0-9]{4}\s+[0-9]{1,3}", date):
        for fmt in ("%d-%m-%Y", "%d.%m.%Y", "%Y-%m-%d"):
            try:
                return datetime.strptime(date, fmt)
            except ValueError:
                continue
        raise ValueError("Некорректная дата. Примеры ввода: 16-12-2026, 16.12.2026, "
                         "2026-12-16 или 2026 350.")

    # Для DOY проверяем границы явно, чтобы исключить переход на следующий год.
    year, doy = map(int, date.split())
    if year == 0:
        raise ValueError("Год должен быть больше нуля.")
    last = 366 if isleap(year) else 365
    if not 1 <= doy <= last:
        raise ValueError(f"В {year} году номер дня должен быть от 1 до {last}.")
    return datetime(year, 1, 1) + timedelta(days=doy - 1)


def sinex_time(value):
    """YY:DDD:SSSSS — год, день года, секунды от начала суток."""
    yy, day, seconds = map(int, value.split(":"))
    year = 1900 + yy if yy >= 50 else 2000 + yy
    return datetime(year, 1, 1) + timedelta(days=day - 1, seconds=seconds)


@dataclass(frozen=True)
class Solution:
    domes: str
    number: str
    position: tuple
    velocity: tuple
    start: str
    end: str


def select_solution(code, date):
    """Сначала собираем все подходящие записи, затем проверяем однозначность."""
    found = False
    dated, undated = [], []
    zero = "00:000:00000"
    with (FOLDER / f"{catalog_frame()}_GNSS.SSC.txt").open(encoding="ascii") as file:
        for line in file:
            # Код в столбцах 33–36, скорости на следующей строке.
            if line[32:36] != code or line[26:30] != "GNSS":
                continue
            found = True
            fields = line[36:].split()
            velocity = next(file)[36:].split()
            number, start, end = fields[6:] or ("—", zero, zero)
            # Интервал [начало, конец). Нулевая метка — открытая граница.
            if start != zero and date < sinex_time(start):
                continue
            if end != zero and date >= sinex_time(end):
                continue
            record = Solution(line[:9], number, tuple(map(float, fields[:3])),
                              tuple(map(float, velocity[:3])), start, end)
            if start == end == zero:
                undated.append(record)
            else:
                dated.append(record)

    if not found:
        raise ValueError(f"Станция {code} не найдена в каталоге.")
    candidates = dated or undated
    if not candidates:
        raise ValueError(f"Для {code} на {date:%d.%m.%Y %H:%M} UTC нет решения в каталоге.")
    if len(candidates) > 1:
        labels = ", ".join(f"{r.domes} SOLN {r.number} [{r.start}, {r.end})" for r in candidates)
        raise ValueError(f"Неоднозначное решение для {code} на {date:%Y-%m-%d %H:%M} UTC. "
                         f"Подходят записи: {labels}")
    return candidates[0]


def solution(code, date):
    """Возвращает XYZ на эпоху 2020.0, скорости и номер решения SOLN."""
    record = select_solution(code, date)
    return record.position, record.velocity, record.number


def psd_result(code, date, xyz):
    """Суммируем смещения после землетрясений в метрах по осям восток, север, вверх."""
    enu = {"E": 0.0, "N": 0.0, "U": 0.0}
    available = False
    active = False
    with (FOLDER / f"{catalog_frame()}-psd-gnss.snx").open(encoding="ascii") as file:
        for line in file:
            if line.startswith("+SOLUTION/ESTIMATE"):
                break
        next(file)  # заголовок
        for line in file:
            if line.startswith("-SOLUTION/ESTIMATE"):
                break
            # В этом файле за каждой амплитудой A следует время релаксации T.
            a = line.split()
            t = next(file).split()
            if a[2] != code:
                continue
            available = True
            elapsed = (date - sinex_time(a[5])) / YEAR
            if elapsed > 0:
                active = True
                model, axis = a[1].split("_")
                u = elapsed / float(t[8])
                enu[axis] += float(a[8]) * (log1p(u) if model == "ALOG" else -expm1(-u))

    if not active:
        status = "no prior events" if available else "not available for station"
        return (0.0, 0.0, 0.0), status

    # Переход из локальной системы ENU в XYZ через широту и долготу на GRS80.
    east, north, up = enu["E"], enu["N"], enu["U"]
    x, y, z = xyz
    lon = atan2(y, x)
    r = hypot(x, y)
    lat = atan2(z, r)
    e2 = 0.00669438002290
    for _ in range(5):
        radius = 6378137 / sqrt(1 - e2 * sin(lat)**2)
        lat = atan2(z + e2 * radius * sin(lat), r)
    horizontal = up * cos(lat) - north * sin(lat)
    dx = horizontal * cos(lon) - east * sin(lon)
    dy = horizontal * sin(lon) + east * cos(lon)
    dz = up * sin(lat) + north * cos(lat)
    return (dx, dy, dz), "applied"


def postseismic(code, date, xyz):
    """Поправки к X, Y, Z в метрах."""
    return psd_result(code, date, xyz)[0]


def seasonal_shift(code, day, record, model):
    """Годовая и полугодовая поправки в XYZ. Возвращает их сумму в метрах."""
    path = FOLDER / f"{catalog_frame()}-Frequencies-XYZ-{model}.txt"
    # В таблицах Frequencies ненумерованным записям каталога соответствует SOLN 1.
    number = "1" if record.number == "—" else record.number
    days = (day - EPOCH).days
    terms = {}
    period = None
    with path.open(encoding="ascii") as file:
        for line in file:
            if line.startswith("Frequency"):
                header = line.split()
                period = float(header[3])
                if period not in (365.25, 182.625) or header[-2:] != ["20:", "1"]:
                    raise ValueError(f"Неизвестный период или эпоха в {path.name}.")
                continue
            if line[1:5] != code:
                continue
            station, point, domes, soln, axis, a, sigma_a, b, sigma_b = line.split()
            if (station, domes, soln) != (code, record.domes, number):
                continue
            if period is None or axis not in ("X", "Y", "Z") or (period, axis) in terms:
                raise ValueError(f"Ошибка или повтор коэффициентов для {code} в {path.name}.")
            # Столбцы a и b — коэффициенты косинуса и синуса в миллиметрах.
            angle = tau * days / period
            terms[period, axis] = float(a) * cos(angle) + float(b) * sin(angle)

    if len(terms) != 6:
        raise ValueError(f"Неполные данные {model} для {code} {record.domes} SOLN {number}.")
    return tuple((terms[365.25, axis] + terms[182.625, axis]) / 1000 for axis in "XYZ")


def print_report(code, day, record, xyz, correction, status, seasonal, shift):
    print(f"Reference frame: {catalog_frame()}")
    print(f"Station: {code}")
    print(f"DOMES: {record.domes}")
    print(f"Solution: {record.number}")
    print(f"Reference epoch: {EPOCH.year}.0")
    print(f"Target date: {day:%Y-%m-%d %H:%M} UTC")
    print(f"DOY: {day:%j}")
    print()
    for axis, value in zip("XYZ", xyz):
        print(f"{axis} = {value:13.4f} m")
    print()
    print(f"PSD correction: {status}")
    if status == "applied":
        print("PSD dX dY dZ (m):", *(f"{v:+.6f}" for v in correction))
    if seasonal:
        print(f"Seasonal correction: applied ({seasonal})")
        print("Seasonal dX dY dZ (mm):", *(f"{v * 1000:+.3f}" for v in shift))
    else:
        print("Seasonal correction: disabled")
    print()
    print(f"DATA_START: {record.start}   DATA_END: {record.end}")
    print("Reference XYZ (m):", *(f"{p:.4f}" for p in record.position))
    print("Velocity XYZ (m/year):", *(f"{v:.5f}" for v in record.velocity))


def calculate(station, date, linear=False, *, psd=None, seasonal=None, report=False):
    """Возвращает XYZ в метрах. Даты — "16-12-2026" или "2026 350".

    По умолчанию PSD включена. psd=False отключает её независимо от seasonal.
    linear=True оставляет только линейное движение.
    """
    if linear and psd:
        raise ValueError("В режиме только линейного движения нельзя включить PSD.")
    if seasonal is not None:
        if not isinstance(seasonal, str) or seasonal.upper() not in ("CM", "CF"):
            raise ValueError("Укажите одну сезонную модель CM или CF.")
        if linear:
            raise ValueError("Линейный режим несовместим с сезонными поправками.")
        seasonal = seasonal.upper()
    code = station.strip().upper()
    if not re.fullmatch("[A-Z0-9]{4}", code):
        raise ValueError("Код станции должен содержать 4 латинские буквы или цифры.")
    day = parse_date(date)
    record = select_solution(code, day)
    years = (day - EPOCH) / YEAR
    xyz = tuple(p + v * years for p, v in zip(record.position, record.velocity))
    if linear or psd is False:
        correction, status = (0, 0, 0), "disabled"
    else:
        correction, status = psd_result(code, day, xyz)
    shift = seasonal_shift(code, day, record, seasonal) if seasonal else (0, 0, 0)
    result = tuple(p + dp + ds for p, dp, ds in zip(xyz, correction, shift))
    if report:
        print_report(code, day, record, result, correction, status, seasonal, shift)
    return result


def run(args):
    """Ввод из командной строки или по подсказкам."""
    parser = argparse.ArgumentParser(
        description="Координаты ITRF2020 на 00:00 UTC. Скорости учитываются всегда. "
                    "По умолчанию PSD включена, сезонные смещения выключены.",
        epilog="Пример расчёта без PSD с сезонными смещениями "
               "— python3 itrf.py TSKB 16-12-2026 --no-psd --seasonal CM",
        allow_abbrev=False,
    )
    parser.add_argument("values", nargs="*", metavar="STATION DATE",
                        help="Код станции и дата (ДД-ММ-ГГГГ, ДД.ММ.ГГГГ, ГГГГ-ММ-ДД или ГГГГ DOY). "
                             "Без аргументов — ввод по подсказкам.")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--linear-only", "--linear", action="store_true",
                       help="Только линейное движение, без PSD и сезонных смещений.")
    modes.add_argument("--seasonal", type=str.upper, choices=("CM", "CF"), action="append",
                       help="Добавить сезонные смещения в системе центра масс (CM) или фигуры (CF).")
    psd_flags = parser.add_mutually_exclusive_group()
    psd_flags.add_argument("--psd", dest="psd", action="store_true",
                           help="Учитывать постсейсмические смещения при наличии модели.")
    psd_flags.add_argument("--no-psd", dest="psd", action="store_false",
                           help="Отключить постсейсмические смещения. Можно сочетать с --seasonal.")
    parser.set_defaults(psd=None)
    options = parser.parse_args(args)
    if options.linear_only and options.psd:
        parser.error("Нельзя одновременно указать --linear-only и --psd.")
    if options.seasonal and len(options.seasonal) > 1:
        parser.error("Укажите только одну сезонную модель.")
    model = options.seasonal[0] if options.seasonal else None
    try:
        if not options.values:
            code = input("Станция (например, NVSK): ")
            date = input("Дата (например, 16-12-2026 или 2026 350): ")
        else:
            code, date = options.values[0], " ".join(options.values[1:])
        calculate(code, date, linear=options.linear_only, psd=options.psd,
                  seasonal=model, report=True)
    except FileNotFoundError as error:
        print(f"Не найден файл {error.filename}", file=sys.stderr)
        return 1
    except (ValueError, OSError, EOFError) as error:
        print(f"Ошибка: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(run(sys.argv[1:]))
