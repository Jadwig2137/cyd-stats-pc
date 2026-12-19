# -*- mode: python ; coding: utf-8 -*-

from PyInstaller.utils.hooks import collect_data_files, collect_submodules


hiddenimports = [
    "psutil",
    "GPUtil",
    "pynvml",
    "pykakasi",
    "PIL",
    "PIL.Image",
    "PIL.ImageOps",
    "serial",
    "serial.tools.list_ports",
    "winrt",
    "winrt.windows",
    "winrt.windows.system",
    "winrt.windows.foundation.collections",
    "winrt.windows.media",
    "winrt.windows.media.control",
    "winrt.windows.storage.streams",
    "win32com",
    "win32com.client",
    "pythoncom",
    "pywintypes",
]
hiddenimports += collect_submodules("winrt")
datas = collect_data_files("pykakasi") + [("../../config/settings.example.json", "config")]


a = Analysis(
    ['send_stats.py'],
    pathex=[],
    binaries=[],
    datas=datas,
    hiddenimports=hiddenimports,
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[],
    noarchive=False,
    optimize=0,
)
pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.datas,
    [],
    name='send_stats',
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    upx_exclude=[],
    runtime_tmpdir=None,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
)
