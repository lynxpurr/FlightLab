"""FLY-007 §12.4.18. Test a supplied constant separation without constructing positions."""
from itertools import product

from intent_crossing_audit import LENGTHS, VALUES
import intent_crossings as crossing
from intent_split_steps import record


def _squares(start, stop, length, separation):
    if (len(start) != 2 or len(stop) != 2
            or any(type(x) is not int or x < 0 for x in (*start, *stop, length, separation))):
        raise ValueError("expected nonnegative integer squared distances")


def compatible(start, stop, length, separation):
    """Check every principal minor of twice the Gram matrix, including degeneracies."""
    _squares(start, stop, length, separation)
    if separation <= 100:
        return False
    # Vectors from the start to the end, tower and arch. All entries are integral.
    a, c = start
    b, d = stop
    x, y, z = 2*length, 2*a, 2*c
    xy, xz, yz = length+a-b, length+c-d, a+c-separation
    if xy*xy > x*y or xz*xz > x*z or yz*yz > y*z:
        return False
    determinant = x*y*z + 2*xy*xz*yz - x*yz*yz - y*xz*xz - z*xy*xy
    return determinant >= 0


def projected(start, stop, length, separation):
    """Independently project onto the landmark baseline and test the remaining triangle."""
    _squares(start, stop, length, separation)
    if separation <= 100:
        return False
    # Squared lengths are scaled by 4*S to avoid square roots or division.
    u = start[0] + separation - start[1]
    v = stop[0] + separation - stop[1]
    first = 4*separation*start[0] - u*u
    last = 4*separation*stop[0] - v*v
    across = 4*separation*length - (u-v)**2
    return min(first, last, across) >= 0 and (across-first-last)**2 <= 4*first*last


def check_record(row, separation):
    """Keep missing evidence distinct from a known contradiction. Do not change the score."""
    crossing.review(row)  # Validate even partial evidence before returning Unknown.
    if separation is None:
        return "Unknown"
    if type(separation) is not int or separation <= 100:
        raise ValueError("expected a fixed squared separation of disjoint closed regions")
    if row["Distances"] is None:
        return "Unknown"
    segments = row["Segments"]
    previous = None
    for point in row["Distances"]:
        step = point["Step"]
        stop = point["Tower2"], point["Arch2"]
        if step == 0 or segments is None:
            # Check every available endpoint even if motion evidence is absent.
            start, length = stop, 0
        else:
            start, length = previous, segments[step-1]["Length2"]
        if not compatible(start, stop, length, separation):
            raise ValueError(f"step {step}: inconsistent fixed landmark separation")
        previous = stop
    return "Unknown" if segments is None else "Consistent"


def review():
    checks = accepted = histories = 0
    for length in LENGTHS:
        pairs = [(a, b) for a, b in product(VALUES, repeat=2) if (length-a-b)**2 <= 4*a*b]
        for (a, b), (c, d) in product(pairs, repeat=2):
            start, stop = (a, c), (b, d)
            for s in (100, 101, 299, 300, 301, 399, 400, 401, 900):
                expected = projected(start, stop, length, s)
                if (compatible(start, stop, length, s) != expected
                        or compatible(stop, start, length, s) != expected
                        or compatible(start[::-1], stop[::-1], length, s) != expected):
                    raise ValueError(f"{start} -> {stop}: inconsistent checks at L={length}, S={s}")
                checks += 1
                accepted += expected

    for name, s in (("Tangent", 300), ("Through", 300), ("ArchFirst", 400), ("TowerFirst", 400)):
        for split, end in ((False, 12), (True, 12), (True, 5), (True, 6), (True, 7)):
            if check_record(record(name, split, end), s) != "Consistent":
                raise ValueError(f"{name}: missing fixed-separation evidence")
            histories += 1
    if checks != 53091 or histories != 20:
        raise ValueError("unexpected separation probe count")
    return dict(Checks=checks, Compatible=accepted, Rejected=checks-accepted, Histories=histories)


if __name__ == "__main__":
    print("PASS FLY-007 synthetic separation checks", review())
