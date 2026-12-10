#!/usr/bin/env python3
"""Checks FanPilot's translations (10 Dec 2026).

Collects every English text the code passes to L.T(...), L.F(...) or L.N(...) in src/**/*.cs and checks that each
language file in src/Localization/lang/ has a translation for it, that no file has keys the code no longer uses,
and that {0}-style placeholders match. Prints a summary and exits with 1 when anything is missing.

    python tools/check_translations.py            # check
    python tools/check_translations.py --keys     # print the English keys as JSON
"""
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "src")
LANG = os.path.join(SRC, "Localization", "lang")

CALL = re.compile(r'\bL\.(?:T|F|N)\(\s*"((?:[^"\\\n]|\\.)*)"')
ESC = re.compile(r'\\(u[0-9a-fA-F]{4}|.)')
PLACEHOLDER = re.compile(r'\{\d+\}')


def unescape(s):
    def repl(m):
        c = m.group(1)
        if c.startswith("u") and len(c) == 5:
            return chr(int(c[1:], 16))
        return {"n": "\n", "r": "\r", "t": "\t", "0": "\0", "\\": "\\", '"': '"', "'": "'"}.get(c, c)
    return ESC.sub(repl, s)


def keys_in_code():
    keys = {}
    for folder, _, files in os.walk(SRC):
        for name in files:
            if not name.endswith(".cs"):
                continue
            path = os.path.join(folder, name)
            with open(path, encoding="utf-8") as f:
                # comments may show examples like L.F("Fan {0}", n): skip them
                text = "\n".join(line for line in f.read().split("\n") if not line.lstrip().startswith("//"))
            for m in CALL.finditer(text):
                key = unescape(m.group(1))
                if key:
                    keys.setdefault(key, os.path.relpath(path, ROOT))
    return keys


def main():
    keys = keys_in_code()
    if "--keys" in sys.argv:
        print(json.dumps(sorted(keys), ensure_ascii=False, indent=1))
        return 0
    files = sorted(f for f in os.listdir(LANG) if f.endswith(".json"))
    problems = 0
    print("%d texts in the code, %d language files" % (len(keys), len(files)))
    for name in files:
        with open(os.path.join(LANG, name), encoding="utf-8") as f:
            data = json.load(f)
        missing = [k for k in keys if not data.get(k)]
        unused = [k for k in data if k not in keys]
        bad = [k for k in keys if data.get(k) and sorted(PLACEHOLDER.findall(k)) != sorted(PLACEHOLDER.findall(data[k]))]
        problems += len(missing) + len(unused) + len(bad)
        print("%-12s %4d translated, %d missing, %d unused, %d placeholder mismatches"
              % (name, len(data) - len(unused), len(missing), len(unused), len(bad)))
        for k in missing[:10]:
            print("    missing:", repr(k), "(" + keys[k] + ")")
        for k in unused[:10]:
            print("    unused:", repr(k))
        for k in bad[:10]:
            print("    placeholders:", repr(k), "->", repr(data[k]))
    print("OK" if problems == 0 else "%d problem(s)" % problems)
    return 0 if problems == 0 else 1


if __name__ == "__main__":
    sys.exit(main())
