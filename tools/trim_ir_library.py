"""Compile only the files of IRremoteESP8266 that sending NEC codes needs.

The library has over 80 sources, one for almost every brand of remote. PlatformIO
would compile them all, even though the linker then drops everything but NEC.
"""

import os

Import("env")  # noqa: F821 (provided by PlatformIO)

NEEDED = {"IRsend.cpp", "IRtimer.cpp", "ir_NEC.cpp"}


def skip_unused(node):
    path = node.srcnode().get_path().replace(os.sep, "/")
    if "/IRremoteESP8266/src/" in path and os.path.basename(path) not in NEEDED:
        return None
    return node


env.AddBuildMiddleware(skip_unused)  # noqa: F821
