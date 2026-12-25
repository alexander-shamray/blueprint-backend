"""This directory's suite, its test classes side by side in processes of their own.

The cases replace the gate's functions inside their own process and write only to temporary directories, so two
classes share nothing. Discovery is unittest's, so a class it would run is one this runs.
"""

from __future__ import annotations

import io
import os
import sys
import unittest
from collections import Counter
from collections.abc import Iterator
from concurrent.futures import ProcessPoolExecutor
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

HERE = Path(__file__).resolve().parent


def cases(suite: unittest.TestSuite) -> Iterator[unittest.TestCase]:
    for test in suite:
        if isinstance(test, unittest.TestSuite):
            yield from cases(test)
        else:
            yield test


def class_of(test: unittest.TestCase) -> str:
    return f"{type(test).__module__}.{type(test).__qualname__}"


def run(directory: str, name: str) -> tuple[int, bool, str]:
    """One class: how many tests ran, whether all passed, and what it printed."""
    printed = io.StringIO()
    with redirect_stdout(printed), redirect_stderr(printed):
        found = cases(unittest.TestLoader().discover(directory))
        suite = unittest.TestSuite(test for test in found if class_of(test) == name)
        result = unittest.TextTestRunner(stream=printed).run(suite)
    return result.testsRun, result.wasSuccessful(), printed.getvalue()


def main(directory: Path = HERE) -> int:
    expected = Counter(map(class_of, cases(unittest.TestLoader().discover(str(directory)))))
    # Most tests first, so no long class is left to run alone at the end.
    names = [name for name, _ in expected.most_common()]
    ran = 0
    failed = []
    with ProcessPoolExecutor(min(os.cpu_count() or 1, 4)) as pool:
        for name, (count, passed, printed) in zip(names, pool.map(run, [str(directory)] * len(names), names)):
            ran += count
            if not passed:
                failed.append(name)
                print(printed, file=sys.stderr)
    print(f"{ran} tests in {len(names)} classes, {len(failed)} classes failed: {', '.join(failed) or 'none'}")
    if ran == 0 or ran != expected.total():
        print(f"{expected.total()} tests were found and {ran} ran", file=sys.stderr)
        return 1
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
