# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise interactive prompts with echo disabled. Reject bytes outside the program's output."""
import errno
import os
import pty
import select
import subprocess
import termios
import time


def terminal(argv, env, cwd, answer, expected, code, prompt=b"How many labels?\r\n"):
    master, slave = pty.openpty()
    try:
        settings = termios.tcgetattr(slave)
        settings[3] &= ~termios.ECHO
        termios.tcsetattr(slave, termios.TCSANOW, settings)
        with subprocess.Popen(argv, env={**env, "TERM": "xterm-256color"}, cwd=cwd,
                              stdin=slave, stdout=slave, stderr=slave, start_new_session=True) as proc:
            os.close(slave)
            slave = -1
            data = b""
            try:
                limit = time.monotonic() + 12
                while True:
                    if data == prompt and answer:
                        os.write(master, answer)
                        answer = None
                    if not select.select([master], [], [], max(0, limit - time.monotonic()))[0]:
                        raise AssertionError(("terminal timeout", argv, data))
                    try:
                        chunk = os.read(master, 4096)
                    except OSError as ex:
                        if ex.errno != errno.EIO:
                            raise
                        break
                    if not chunk:
                        break
                    data += chunk
                    if not (prompt + expected).startswith(data):
                        raise AssertionError((argv, data))
                if answer or data != prompt + expected or proc.wait(timeout=4) != code:
                    raise AssertionError((argv, data, proc.returncode))
            finally:
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()
    finally:
        if slave != -1:
            os.close(slave)
        os.close(master)


def prompts(argv, env, cwd):
    terminal(argv, env, cwd, b"13\n", b"Price 160 cents\r\n", 0)
    terminal(argv, env, cwd, b"-1\n", b"Contract\r\n", 1)
    terminal(argv, env, cwd, b"four\n", b"InvalidValue\r\n", 1)
