"""Find C# code by its tokens, so the build and its checks do not depend on how the source is formatted.

An anchor is a piece of C# text. It matches the same token sequence with any whitespace between tokens, and with
or without a trailing comma before a closing bracket (which a formatter adds to a multi-line initializer). String,
char and comment tokens keep their text; a comment's words may be spaced differently.
"""
from __future__ import annotations

import re

TOKEN = re.compile(r'@"(?:[^"]|"")*"|\$?"(?:[^"\\\n]|\\.)*"|\'(?:[^\'\\\n]|\\.)*\'|//[^\n]*|/\*.*?\*/|\w+|\S', re.S)


def anchor(text: str) -> re.Pattern:
    parts, previous_word = [], False
    for token in TOKEN.findall(text):
        word = re.fullmatch(r"\w+", token) is not None
        if parts:
            parts.append(r"\s*,?\s*" if token in ("}", "]") else r"\s+" if previous_word and word else r"\s*")
        if token.startswith("//"):
            parts.append(r"//[ \t]*" + r"[ \t]+".join(map(re.escape, token[2:].split())))
        else:
            parts.append(re.escape(token))
        previous_word = word
    return re.compile("".join(parts))


def count(source: str, text: str) -> int:
    return len(anchor(text).findall(source))


def contains(source: str, text: str) -> bool:
    return anchor(text).search(source) is not None


def find(source: str, text: str, start: int = 0, *, end: bool = False) -> int:
    """Position of the first match at or after start (its end when end is True); -1 when absent."""
    match = anchor(text).search(source, start)
    return -1 if not match else match.end() if end else match.start()


def enclosing_block_end(source: str, start: int) -> int:
    """Position of the '}' that closes the block containing start, skipping strings, chars and comments; -1 if none."""
    depth, i = 0, start
    while i < len(source):
        if source[i].isspace():
            i += 1
            continue
        match = TOKEN.match(source, i)
        token = match.group(0)
        if token == "{":
            depth += 1
        elif token == "}":
            if depth == 0:
                return i
            depth -= 1
        i = match.end()
    return -1
