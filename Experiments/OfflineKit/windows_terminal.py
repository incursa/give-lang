# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run one Counter command against a private Windows console and redirected streams."""
from contextlib import contextmanager
import ctypes
from ctypes.wintypes import BOOL, DWORD, HANDLE, WCHAR, WORD
import msvcrt
import os
import subprocess
import sys


# INPUT_RECORD with a KEY_EVENT_RECORD in its union.
class Key(ctypes.Structure):
    _fields_ = [("kind", WORD), ("down", BOOL), ("count", WORD), ("key", WORD),
                ("scan", WORD), ("char", WCHAR), ("state", DWORD)]


def check(ok, detail):
    if not ok:
        raise AssertionError(detail)


def win(ok):
    if not ok:
        raise ctypes.WinError(ctypes.get_last_error())


@contextmanager
def console_file(name):
    # Pass the native, bidirectional console handles to the child and Win32.
    fd = os.open(name, os.O_RDWR | os.O_BINARY)
    try:
        yield fd
    finally:
        os.close(fd)


def terminal(command):
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    # The test runner creates a hidden console. Never write input events or
    # change a code page in a console attached to the developer's shell.
    owners = (DWORD * 2)()
    check(kernel.GetConsoleProcessList(owners, 2) == 1 and owners[0] == os.getpid(),
          "Expected a private console")
    win(kernel.SetConsoleCP(437))
    win(kernel.SetConsoleOutputCP(437))

    prompt = "Quantit\u00e9? "
    label = "\u03bb\u00e9"
    with console_file("CONIN$") as keyboard, console_file("CONOUT$") as screen:
        keys = HANDLE(msvcrt.get_osfhandle(keyboard))
        display = HANDLE(msvcrt.get_osfhandle(screen))
        count = DWORD()

        # Terminal input must survive a legacy code page. Output is a byte pipe.
        text = "41\r" + label + "\r"
        records = (Key * len(text))(*(Key(1, True, 1, 13 if ch == "\r" else 0, 0, ch, 0) for ch in text))
        win(kernel.WriteConsoleInputW(keys, records, len(text), ctypes.byref(count)))
        check(count.value == len(text), "Short console input")
        p = subprocess.run(command, stdin=keyboard, capture_output=True, timeout=90)
        check((p.returncode, p.stdout, p.stderr) == (7, (prompt + "42\n" + label + "\n").encode(), b""),
              (command, p.returncode, p.stdout, p.stderr))

        # Exercise stdout and stderr independently. COORD zero is the origin.
        for error, expected in [(False, prompt), (True, "InvalidValue")]:
            win(kernel.SetConsoleCursorPosition(display, 0))
            p = subprocess.run(command, input=b"x\n", timeout=90,
                               stdout=subprocess.PIPE if error else screen,
                               stderr=screen if error else subprocess.PIPE)
            check(p.returncode == 1 and (p.stdout == prompt.encode() if error else p.stderr == b"InvalidValue\n"),
                  (command, p.returncode, p.stdout, p.stderr))
            chars = ctypes.create_unicode_buffer(len(expected) + 1)
            win(kernel.ReadConsoleOutputCharacterW(display, chars, len(expected), 0, ctypes.byref(count)))
            check(count.value == len(expected) and chars.value == expected, (command, chars.value, expected))
    check(kernel.GetConsoleCP() == kernel.GetConsoleOutputCP() == 437, "Child changed the console code page")


if __name__ == "__main__":
    terminal(sys.argv[1:])
