# -*- coding: utf-8 -*-
"""
魔女之泉 3 Re:Fine（WitchSpring3 Re:Fine）修改器 —— 桌面安装与管理器（GUI + CLI）
================================================================================

功能：
  1. 自动探测 Steam 游戏目录与 Steam Cloud 云存档目录（userdata\\*\\1592520\\remote）
  2. 检查 BepInEx 5 框架状态，一键安装 / 升级 / 卸载 WS3Trainer.dll（自动停用冲突旧插件）
  3. 可视化修改 BepInEx\\config\\ws3.trainer.enhanced.cfg 默认开关、快捷键、加速倍率与缩放
  4. 一键将 Steam 云存档备份至独立非云端目录 %LOCALAPPDATA%\\WS3Trainer\\backups\\
  5. 默认通过 steam://rungameid/1592520 启动游戏，确保 Steam 云存档与覆盖层正常工作

命令行模式：
    python ws3_trainer_gui.py --install [--game-dir <目录>]
    python ws3_trainer_gui.py --uninstall [--game-dir <目录>]
    python ws3_trainer_gui.py --backup-saves [--backup-dir <目录>]
    python ws3_trainer_gui.py --launch [--direct]
"""
from __future__ import annotations

import datetime
import os
import re
import shutil
import subprocess
import sys
import threading
import webbrowser

try:
    import winreg
except ImportError:
    winreg = None

APP_VERSION = "1.2.0"
APP_ID = "1592520"
GAME_FOLDER_NAME = "WitchSpring3"
GAME_EXE_NAME = "WitchSpring3 ReFine.exe"
PLUGIN_DLL_NAME = "WS3Trainer.dll"
OLD_CONFLICT_DLL = "WitchSpring3GUIMod.dll"
CFG_REL_PATH = os.path.join("BepInEx", "config", "ws3.trainer.enhanced.cfg")
LOG_REL_PATH = os.path.join("BepInEx", "LogOutput.log")
BEPINEX_URL = "https://github.com/BepInEx/BepInEx/releases/latest"

HOTKEY_CHOICES = ["F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8"]
SPEED_CHOICES = ["1.5", "2.0", "3.0", "4.0", "5.0"]
SCALE_CHOICES = ["0.8", "0.9", "1.0", "1.1", "1.2", "1.4", "1.6", "1.8", "2.0"]

# 统一视觉风格（浅纸色 + 青绿主色 + 仿宋/Times New Roman）
COLOR_BG = "#F6F5F0"
COLOR_CARD = "#FFFFFF"
COLOR_BORDER = "#DDD8CE"
COLOR_PRIMARY = "#2F645E"
COLOR_PRIMARY_DARK = "#244E49"
COLOR_DANGER = "#A63D3D"
COLOR_TEXT = "#1E1E1E"
COLOR_MUTED = "#5A5A5A"

FONT_CN = "FangSong"
FONT_EN = "Times New Roman"


def resource_path(rel_path: str) -> str:
    base = getattr(sys, "_MEIPASS", os.path.dirname(os.path.abspath(__file__)))
    return os.path.join(base, rel_path)


def find_embedded_dll() -> str | None:
    for cand in (
        resource_path(os.path.join("payload", PLUGIN_DLL_NAME)),
        resource_path(os.path.join("dist", PLUGIN_DLL_NAME)),
    ):
        if os.path.isfile(cand):
            return cand
    return None


def default_backup_dir() -> str:
    local_app = os.environ.get("LOCALAPPDATA") or os.path.join(
        os.path.expanduser("~"), "AppData", "Local"
    )
    return os.path.join(local_app, "WS3Trainer", "backups")


# --------------------------------------------------------------------------- #
# 自动探测 Steam 库、游戏目录与云存档目录
# --------------------------------------------------------------------------- #
def _steam_roots_and_libs() -> tuple[list[str], list[str]]:
    roots: list[str] = []
    seen_roots: set[str] = set()

    def _add_root(path: str):
        norm = os.path.normpath(path)
        key = os.path.normcase(norm)
        if os.path.isdir(norm) and key not in seen_roots:
            seen_roots.add(key)
            roots.append(norm)

    if winreg is not None:
        for hive, subkey in (
            (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam"),
        ):
            try:
                with winreg.OpenKey(hive, subkey) as k:
                    for val_name in ("SteamPath", "InstallPath"):
                        try:
                            val, _ = winreg.QueryValueEx(k, val_name)
                            if val:
                                _add_root(val)
                        except OSError:
                            pass
            except OSError:
                pass

    for drive in ("C:", "D:", "E:", "F:", "G:"):
        for sub in ("Steam", "steam", r"Program Files (x86)\Steam", r"Program Files\Steam"):
            _add_root(f"{drive}\\{sub}")

    libs: list[str] = []
    seen_libs: set[str] = set()

    def _add_lib(path: str):
        norm = os.path.normpath(path)
        key = os.path.normcase(norm)
        if os.path.isdir(norm) and key not in seen_libs:
            seen_libs.add(key)
            libs.append(norm)

    for r in roots:
        _add_lib(r)
        vdf = os.path.join(r, "steamapps", "libraryfolders.vdf")
        if os.path.isfile(vdf):
            try:
                txt = open(vdf, encoding="utf-8", errors="replace").read()
            except OSError:
                continue
            for m in re.finditer(r'"path"\s*"([^"]+)"', txt):
                _add_lib(m.group(1).replace("\\\\", "\\"))
    return roots, libs


def find_game_dir() -> str | None:
    _roots, libs = _steam_roots_and_libs()
    for lib in libs:
        cand = os.path.join(lib, "steamapps", "common", GAME_FOLDER_NAME)
        if os.path.isfile(os.path.join(cand, GAME_EXE_NAME)):
            return cand
    return None


def find_cloud_save_dirs() -> list[str]:
    roots, _libs = _steam_roots_and_libs()
    out: list[str] = []
    for r in roots:
        udir = os.path.join(r, "userdata")
        if not os.path.isdir(udir):
            continue
        for acct in os.listdir(udir):
            rem = os.path.join(udir, acct, APP_ID, "remote")
            if os.path.isdir(rem) and rem not in out:
                out.append(rem)
    return out


# --------------------------------------------------------------------------- #
# 状态检查与 BepInEx .cfg 读写
# --------------------------------------------------------------------------- #
def check_status(game_dir: str) -> dict:
    ok_game = bool(game_dir) and os.path.isfile(os.path.join(game_dir, GAME_EXE_NAME))
    if not ok_game:
        return {
            "game_ok": False,
            "bepinex_ok": False,
            "plugin_ok": False,
            "plugin_size": 0,
            "conflict_ok": False,
        }
    bepinex_ok = (
        os.path.isfile(os.path.join(game_dir, "winhttp.dll"))
        and os.path.isfile(os.path.join(game_dir, "BepInEx", "core", "BepInEx.dll"))
    )
    plugin_path = os.path.join(game_dir, "BepInEx", "plugins", PLUGIN_DLL_NAME)
    plugin_ok = os.path.isfile(plugin_path)
    conflict_ok = os.path.isfile(os.path.join(game_dir, "BepInEx", "plugins", OLD_CONFLICT_DLL))
    return {
        "game_ok": True,
        "bepinex_ok": bepinex_ok,
        "plugin_ok": plugin_ok,
        "plugin_size": os.path.getsize(plugin_path) if plugin_ok else 0,
        "conflict_ok": conflict_ok,
    }


def _parse_cfg_values(path: str) -> dict[str, str]:
    vals: dict[str, str] = {}
    if not os.path.isfile(path):
        return vals
    try:
        txt = open(path, encoding="utf-8-sig", errors="replace").read()
    except OSError:
        return vals
    sec = ""
    for raw in txt.splitlines():
        line = raw.strip()
        if not line or line.startswith("#") or line.startswith(";"):
            continue
        if line.startswith("[") and line.endswith("]"):
            sec = line[1:-1].strip()
            continue
        if "=" in line:
            k, v = line.split("=", 1)
            vals[f"{sec}.{k.strip()}"] = v.strip()
    return vals


def load_trainer_cfg(game_dir: str) -> dict:
    path = os.path.join(game_dir, CFG_REL_PATH)
    raw = _parse_cfg_values(path)

    def _bool(key: str, default: bool = False) -> bool:
        v = raw.get(key, "").lower()
        if v in ("true", "1", "yes"):
            return True
        if v in ("false", "0", "no"):
            return False
        return default

    spd = raw.get("战斗.加速倍率", "2.0")
    try:
        spd = f"{float(spd):.1f}"
    except ValueError:
        spd = "2.0"

    scl = raw.get("界面.缩放", "1.0")
    try:
        scl = f"{float(scl):.1f}"
    except ValueError:
        scl = "1.0"

    hk = raw.get("界面.快捷键", "F1").upper()
    if hk not in HOTKEY_CHOICES:
        hk = "F1"

    return {
        "god": _bool("战斗.无敌模式", False),
        "one_hit": _bool("战斗.一击必杀", False),
        "inf_mp": _bool("战斗.无限MP", False),
        "inf_sp": _bool("战斗.无限SP", False),
        "speed_on": _bool("战斗.加速开启", False),
        "speed_val": spd,
        "hotkey": hk,
        "scale": scl,
    }


def save_trainer_cfg(game_dir: str, cfg: dict) -> str:
    path = os.path.join(game_dir, CFG_REL_PATH)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    updates = {
        ("战斗", "无敌模式"): "true" if cfg["god"] else "false",
        ("战斗", "一击必杀"): "true" if cfg["one_hit"] else "false",
        ("战斗", "无限MP"): "true" if cfg["inf_mp"] else "false",
        ("战斗", "无限SP"): "true" if cfg["inf_sp"] else "false",
        ("战斗", "加速开启"): "true" if cfg["speed_on"] else "false",
        ("战斗", "加速倍率"): str(float(cfg["speed_val"])),
        ("界面", "快捷键"): str(cfg["hotkey"]),
        ("界面", "缩放"): str(float(cfg["scale"])),
    }

    if os.path.isfile(path):
        lines = open(path, encoding="utf-8-sig", errors="replace").read().splitlines()
        out_lines: list[str] = []
        sec = ""
        seen: set[tuple[str, str]] = set()
        for line in lines:
            st = line.strip()
            if st.startswith("[") and st.endswith("]"):
                sec = st[1:-1].strip()
                out_lines.append(line)
                continue
            if not st.startswith("#") and not st.startswith(";") and "=" in line:
                k = line.split("=", 1)[0].strip()
                if (sec, k) in updates:
                    out_lines.append(f"{k} = {updates[(sec, k)]}")
                    seen.add((sec, k))
                    continue
            out_lines.append(line)
        # 补写缺失键
        missing_by_sec: dict[str, list[tuple[str, str]]] = {}
        for (s_name, k_name), v_str in updates.items():
            if (s_name, k_name) not in seen:
                missing_by_sec.setdefault(s_name, []).append((k_name, v_str))
        for s_name, kv_list in missing_by_sec.items():
            out_lines.append("")
            out_lines.append(f"[{s_name}]")
            for k_name, v_str in kv_list:
                out_lines.append(f"{k_name} = {v_str}")
        text = "\n".join(out_lines) + "\n"
    else:
        text = (
            f"## Settings file was created by plugin WS3 Trainer Enhanced v{APP_VERSION}\n"
            "## Plugin GUID: ws3.trainer.enhanced\n\n"
            "[战斗]\n"
            f"无敌模式 = {updates[('战斗', '无敌模式')]}\n"
            f"一击必杀 = {updates[('战斗', '一击必杀')]}\n"
            f"无限MP = {updates[('战斗', '无限MP')]}\n"
            f"无限SP = {updates[('战斗', '无限SP')]}\n"
            f"加速开启 = {updates[('战斗', '加速开启')]}\n"
            f"加速倍率 = {updates[('战斗', '加速倍率')]}\n\n"
            "[界面]\n"
            f"缩放 = {updates[('界面', '缩放')]}\n"
            "窗口X = -1\n"
            "窗口Y = -1\n"
            f"快捷键 = {updates[('界面', '快捷键')]}\n"
            "页签 = 0\n"
        )

    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)
    os.replace(tmp, path)
    return path


# --------------------------------------------------------------------------- #
# 安装 / 卸载 / 备份云存档 / 启动
# --------------------------------------------------------------------------- #
def do_install(game_dir: str, cfg: dict, log=print) -> bool:
    st = check_status(game_dir)
    if not st["game_ok"]:
        log(f"[x] 未找到 {GAME_EXE_NAME}")
        return False
    if not st["bepinex_ok"]:
        log("[x] 未检测到 BepInEx 5 框架（缺少 winhttp.dll 或 BepInEx\\core\\BepInEx.dll）。")
        log("    请先下载 BepInEx 5 x64 并解压到游戏根目录后再安装插件。")
        return False

    src_dll = find_embedded_dll()
    if not src_dll:
        log(f"[x] 找不到内嵌的 {PLUGIN_DLL_NAME}")
        return False

    plugins_dir = os.path.join(game_dir, "BepInEx", "plugins")
    os.makedirs(plugins_dir, exist_ok=True)

    old_dll = os.path.join(plugins_dir, OLD_CONFLICT_DLL)
    if os.path.isfile(old_dll):
        log(f"[1/3] 停用冲突旧插件：{OLD_CONFLICT_DLL} -> .disabled")
        shutil.move(old_dll, old_dll + ".disabled")
    else:
        log("[1/3] 检查冲突插件：无冲突")

    dst_dll = os.path.join(plugins_dir, PLUGIN_DLL_NAME)
    log(f"[2/3] 安装 {PLUGIN_DLL_NAME} v{APP_VERSION} -> BepInEx\\plugins\\")
    shutil.copy2(src_dll, dst_dll)

    cfg_path = save_trainer_cfg(game_dir, cfg)
    log(f"[3/3] 保存默认配置 -> {os.path.basename(cfg_path)}")
    log("安装完成！进游戏后按 " + cfg["hotkey"] + " 打开/隐藏修改器菜单。")
    return True


def do_uninstall(game_dir: str, log=print) -> bool:
    plugin_path = os.path.join(game_dir, "BepInEx", "plugins", PLUGIN_DLL_NAME)
    if os.path.isfile(plugin_path):
        os.remove(plugin_path)
        log(f"已卸载插件：{plugin_path}")
    else:
        log("插件当前未安装，无需卸载。")
    log("说明：BepInEx 框架、游戏本体与 Steam 云存档均未被修改。")
    return True


def do_backup_cloud_saves(backup_root: str | None = None, log=print) -> tuple[bool, str]:
    save_dirs = find_cloud_save_dirs()
    if not save_dirs:
        log("[x] 未检测到 Steam 云存档目录（userdata\\*\\1592520\\remote）。")
        return False, ""

    base = backup_root or default_backup_dir()
    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    dst_root = os.path.join(base, ts)
    os.makedirs(dst_root, exist_ok=True)

    total = 0
    for sdir in save_dirs:
        acct = os.path.basename(os.path.dirname(os.path.dirname(sdir)))
        dst_acct = os.path.join(dst_root, acct)
        os.makedirs(dst_acct, exist_ok=True)
        for fn in sorted(os.listdir(sdir)):
            ap = os.path.join(sdir, fn)
            if os.path.isfile(ap):
                shutil.copy2(ap, os.path.join(dst_acct, fn))
                total += 1
    log(f"已备份 {total} 个云存档文件至独立目录：{dst_root}")
    log("（原 Steam 云存档目录零写入，不受任何干扰）")
    return True, dst_root


def launch_game(game_dir: str, log=print, direct: bool = False) -> bool:
    if not direct:
        try:
            log(f"通过 Steam 启动游戏（steam://rungameid/{APP_ID}，保留云存档同步与覆盖层）...")
            os.startfile(f"steam://rungameid/{APP_ID}")
            return True
        except Exception as exc:  # noqa: BLE001
            log(f"[warn] Steam 启动协议失败，改为直接启动：{exc}")
    exe = os.path.join(game_dir, GAME_EXE_NAME)
    if not os.path.isfile(exe):
        log(f"[x] 找不到 {exe}")
        return False
    log(f"直接启动：{exe}")
    subprocess.Popen([exe], cwd=game_dir)
    return True


# --------------------------------------------------------------------------- #
# GUI
# --------------------------------------------------------------------------- #
def run_gui() -> None:
    import tkinter as tk
    from tkinter import filedialog, messagebox, ttk

    root = tk.Tk()
    root.title(f"魔女之泉 3 Re:Fine 修改器  v{APP_VERSION}")
    root.geometry("860x780")
    root.minsize(820, 740)
    root.configure(bg=COLOR_BG)

    style = ttk.Style(root)
    style.theme_use("clam")
    style.configure(".", background=COLOR_BG, foreground=COLOR_TEXT, font=(FONT_CN, 11))
    style.configure("TFrame", background=COLOR_BG)
    style.configure("Card.TFrame", background=COLOR_CARD)
    style.configure("TLabelframe", background=COLOR_CARD, bordercolor=COLOR_BORDER, relief="solid")
    style.configure("TLabelframe.Label", background=COLOR_CARD, foreground=COLOR_PRIMARY, font=(FONT_CN, 11))
    style.configure("TLabel", background=COLOR_CARD, foreground=COLOR_TEXT, font=(FONT_CN, 11))
    style.configure("Muted.TLabel", background=COLOR_CARD, foreground=COLOR_MUTED, font=(FONT_CN, 10))
    style.configure("TCheckbutton", background=COLOR_CARD, foreground=COLOR_TEXT, font=(FONT_CN, 11))
    style.map("TCheckbutton", background=[("active", COLOR_CARD)])
    style.configure("TButton", background="#ECE8DF", foreground=COLOR_TEXT, padding=(11, 6), font=(FONT_CN, 11), bordercolor=COLOR_BORDER)
    style.map("TButton", background=[("active", "#E0DBD0"), ("disabled", "#F0EDE6")])
    style.configure("Primary.TButton", background=COLOR_PRIMARY, foreground="#FFFFFF", padding=(13, 6), font=(FONT_CN, 11), bordercolor=COLOR_PRIMARY_DARK)
    style.map("Primary.TButton", background=[("active", COLOR_PRIMARY_DARK), ("disabled", "#94ACA8")])
    style.configure("Danger.TButton", background="#F7ECEC", foreground=COLOR_DANGER, padding=(11, 6), font=(FONT_CN, 11), bordercolor="#DFBDBD")
    style.map("Danger.TButton", background=[("active", "#EEDADA"), ("disabled", "#F3ECEC")])

    banner = tk.Frame(root, bg=COLOR_PRIMARY, height=64)
    banner.pack(fill=tk.X)
    banner.pack_propagate(False)
    tk.Label(banner, text="魔女之泉 3 Re:Fine  修改器", bg=COLOR_PRIMARY, fg="#FFFFFF", font=(FONT_CN, 16)).pack(
        side=tk.LEFT, padx=18, pady=(10, 8)
    )
    tk.Label(
        banner,
        text=f"WS3 Trainer Enhanced  v{APP_VERSION}  (BepInEx 5 / Cloud-Safe)",
        bg=COLOR_PRIMARY,
        fg="#DCEAE7",
        font=(FONT_EN, 10),
    ).pack(side=tk.LEFT, padx=(4, 0), pady=(16, 8))

    body = ttk.Frame(root, style="TFrame", padding=12)
    body.pack(fill=tk.BOTH, expand=True)

    detected_dir = find_game_dir() or ""
    init_cfg = load_trainer_cfg(detected_dir) if detected_dir else {
        "god": False, "one_hit": False, "inf_mp": False, "inf_sp": False,
        "speed_on": False, "speed_val": "2.0", "hotkey": "F1", "scale": "1.0",
    }

    game_dir_var = tk.StringVar(value=detected_dir)
    status_var = tk.StringVar()
    god_var = tk.BooleanVar(value=init_cfg["god"])
    one_hit_var = tk.BooleanVar(value=init_cfg["one_hit"])
    inf_mp_var = tk.BooleanVar(value=init_cfg["inf_mp"])
    inf_sp_var = tk.BooleanVar(value=init_cfg["inf_sp"])
    speed_on_var = tk.BooleanVar(value=init_cfg["speed_on"])
    speed_val_var = tk.StringVar(value=init_cfg["speed_val"])
    hotkey_var = tk.StringVar(value=init_cfg["hotkey"])
    scale_var = tk.StringVar(value=init_cfg["scale"])

    action_buttons: list[ttk.Button] = []
    busy = {"flag": False}

    # 游戏目录与状态体检
    dir_box = ttk.LabelFrame(body, text="游戏目录与 BepInEx 5 状态体检", padding=10)
    dir_box.pack(fill=tk.X, pady=(0, 8))
    erow = ttk.Frame(dir_box, style="Card.TFrame")
    erow.pack(fill=tk.X)
    ttk.Entry(erow, textvariable=game_dir_var, font=(FONT_EN, 10)).pack(side=tk.LEFT, fill=tk.X, expand=True)

    def refresh_status():
        d = game_dir_var.get().strip()
        st = check_status(d)
        if not st["game_ok"]:
            status_var.set(f"未找到 {GAME_EXE_NAME}，请手动浏览选择目录")
            status_lbl.configure(fg=COLOR_DANGER)
            b_bep.pack(side=tk.RIGHT)
            return
        bep_txt = "BepInEx 5 已就绪" if st["bepinex_ok"] else "缺失 BepInEx 5 框架"
        plg_txt = f"WS3Trainer 已安装（{st['plugin_size']:,} 字节）" if st["plugin_ok"] else "WS3Trainer 未安装"
        cnf_txt = "  |  检测到冲突旧插件（安装时将自动停用）" if st["conflict_ok"] else ""
        status_var.set(f"{bep_txt}  |  {plg_txt}{cnf_txt}")
        status_lbl.configure(fg=COLOR_PRIMARY if (st["bepinex_ok"] and st["plugin_ok"] and not st["conflict_ok"]) else (COLOR_DANGER if not st["bepinex_ok"] else COLOR_MUTED))
        if st["bepinex_ok"]:
            b_bep.pack_forget()
        else:
            b_bep.pack(side=tk.RIGHT)

    def browse():
        d = filedialog.askdirectory(title="选择 WitchSpring3 游戏目录")
        if d:
            norm = os.path.normpath(d)
            game_dir_var.set(norm)
            cfg = load_trainer_cfg(norm)
            god_var.set(cfg["god"])
            one_hit_var.set(cfg["one_hit"])
            inf_mp_var.set(cfg["inf_mp"])
            inf_sp_var.set(cfg["inf_sp"])
            speed_on_var.set(cfg["speed_on"])
            speed_val_var.set(cfg["speed_val"])
            hotkey_var.set(cfg["hotkey"])
            scale_var.set(cfg["scale"])
            refresh_status()

    ttk.Button(erow, text="浏览...", command=browse).pack(side=tk.LEFT, padx=(8, 0))
    srow = ttk.Frame(dir_box, style="Card.TFrame")
    srow.pack(fill=tk.X, pady=(6, 0))
    status_lbl = tk.Label(srow, textvariable=status_var, bg=COLOR_CARD, fg=COLOR_MUTED, font=(FONT_CN, 10), anchor="w")
    status_lbl.pack(side=tk.LEFT, fill=tk.X, expand=True)
    b_bep = ttk.Button(srow, text="下载 BepInEx 5", command=lambda: webbrowser.open(BEPINEX_URL))

    # 默认配置
    cfg_box = ttk.LabelFrame(body, text="默认配置（写入 BepInEx\\config\\ws3.trainer.enhanced.cfg，进游戏后随时可改）", padding=10)
    cfg_box.pack(fill=tk.X, pady=(0, 8))
    for var, name, desc in (
        (god_var, "无敌模式", "跳过我方阵营（含召唤玩偶）受到的战斗伤害（剧情必败战请关闭）"),
        (one_hit_var, "一击必杀", "对敌人造成的伤害提升至必定致死"),
        (inf_mp_var, "无限 MP", "每帧将主角法力值保持在上限"),
        (inf_sp_var, "无限 SP", "每帧抬升至 9999，关闭时自动还原原始数值"),
        (speed_on_var, "游戏加速", "仅在非暂停状态下加速，避免强行解冻暂停/过场动画"),
    ):
        r = ttk.Frame(cfg_box, style="Card.TFrame")
        r.pack(fill=tk.X, pady=2)
        ttk.Checkbutton(r, text=name, variable=var, width=14).pack(side=tk.LEFT)
        ttk.Label(r, text=desc, style="Muted.TLabel").pack(side=tk.LEFT)

    prow = ttk.Frame(cfg_box, style="Card.TFrame")
    prow.pack(fill=tk.X, pady=(8, 2))
    ttk.Label(prow, text="呼出快捷键：").pack(side=tk.LEFT)
    ttk.Combobox(prow, textvariable=hotkey_var, values=HOTKEY_CHOICES, width=5, state="readonly", font=(FONT_EN, 10)).pack(side=tk.LEFT, padx=(0, 18))
    ttk.Label(prow, text="加速倍率：").pack(side=tk.LEFT)
    ttk.Combobox(prow, textvariable=speed_val_var, values=SPEED_CHOICES, width=5, state="readonly", font=(FONT_EN, 10)).pack(side=tk.LEFT, padx=(0, 18))
    ttk.Label(prow, text="界面缩放：").pack(side=tk.LEFT)
    ttk.Combobox(prow, textvariable=scale_var, values=SCALE_CHOICES, width=5, state="readonly", font=(FONT_EN, 10)).pack(side=tk.LEFT)

    # 游戏内功能速查
    info_box = ttk.LabelFrame(body, text="游戏内菜单说明（5 页签：常用 / 角色属性 / 物品 / 战斗 / 设置）", padding=10)
    info_box.pack(fill=tk.X, pady=(0, 8))
    tk.Label(
        info_box,
        text=(
            "· 进游戏后按 F1（或上方自定义按键）打开菜单；按 F9 写入只读诊断日志。\n"
            "· 支持直接修改金钱、灵魂、灵魂石等级、天数、全员基础属性/熟练度、全物品动态搜索添加与战斗实时血条秒杀。\n"
            "· 云存档兼容：修改器与配置仅留在游戏目录 BepInEx\\ 内，备份功能存至独立非云端目录 %LOCALAPPDATA%\\WS3Trainer\\backups\\。"
        ),
        bg=COLOR_CARD,
        fg=COLOR_MUTED,
        font=(FONT_CN, 10),
        justify="left",
        anchor="w",
        wraplength=780,
    ).pack(fill=tk.X)

    # 日志
    log_box = ttk.LabelFrame(body, text="运行日志", padding=8)
    log_box.pack(fill=tk.BOTH, expand=True, pady=(0, 10))
    log_txt = tk.Text(log_box, height=8, wrap=tk.WORD, bg="#FAF9F5", fg=COLOR_TEXT, relief="solid", bd=1, font=(FONT_CN, 10))
    log_txt.pack(fill=tk.BOTH, expand=True)

    def log_safe(msg: str):
        def _append():
            log_txt.insert(tk.END, str(msg) + "\n")
            log_txt.see(tk.END)
        root.after(0, _append)

    def set_busy(flag: bool):
        busy["flag"] = flag
        st = "disabled" if flag else "normal"
        for b in action_buttons:
            b.configure(state=st)

    def run_bg(fn):
        if busy["flag"]:
            return
        set_busy(True)

        def _work():
            try:
                fn()
            except Exception as exc:  # noqa: BLE001
                log_safe(f"[x] 错误：{exc}")
            finally:
                root.after(0, lambda: (set_busy(False), refresh_status()))

        threading.Thread(target=_work, daemon=True).start()

    def cur_cfg() -> dict:
        return {
            "god": bool(god_var.get()),
            "one_hit": bool(one_hit_var.get()),
            "inf_mp": bool(inf_mp_var.get()),
            "inf_sp": bool(inf_sp_var.get()),
            "speed_on": bool(speed_on_var.get()),
            "speed_val": speed_val_var.get(),
            "hotkey": hotkey_var.get(),
            "scale": scale_var.get(),
        }

    def check_dir() -> str | None:
        d = game_dir_var.get().strip()
        if not d or not os.path.isfile(os.path.join(d, GAME_EXE_NAME)):
            messagebox.showerror("目录无效", f"未在指定目录找到 {GAME_EXE_NAME}")
            return None
        return d

    def on_install_launch():
        d = check_dir()
        if not d:
            return
        cfg = cur_cfg()
        run_bg(lambda: do_install(d, cfg, log_safe) and launch_game(d, log_safe))

    def on_install_only():
        d = check_dir()
        if not d:
            return
        cfg = cur_cfg()
        run_bg(lambda: do_install(d, cfg, log_safe))

    def on_launch():
        d = check_dir()
        if not d:
            return
        run_bg(lambda: launch_game(d, log_safe))

    def on_uninstall():
        d = check_dir()
        if not d:
            return
        if not messagebox.askyesno("确认卸载", f"确定从游戏目录移除 {PLUGIN_DLL_NAME} 吗？"):
            return
        run_bg(lambda: do_uninstall(d, log_safe))

    def on_backup():
        run_bg(lambda: do_backup_cloud_saves(log=log_safe))

    def on_open_log():
        d = game_dir_var.get().strip()
        lp = os.path.join(d, LOG_REL_PATH)
        if os.path.isfile(lp):
            os.startfile(lp)
        else:
            messagebox.showinfo("提示", "尚未生成 BepInEx\\LogOutput.log，请先启动一次游戏。")

    btns = ttk.Frame(body, style="TFrame")
    btns.pack(fill=tk.X)
    b1 = ttk.Button(btns, text="安装并启动", style="Primary.TButton", command=on_install_launch)
    b2 = ttk.Button(btns, text="仅安装", command=on_install_only)
    b3 = ttk.Button(btns, text="Steam 启动", command=on_launch)
    b4 = ttk.Button(btns, text="备份云存档", command=on_backup)
    b5 = ttk.Button(btns, text="日志", command=on_open_log)
    b6 = ttk.Button(btns, text="卸载", style="Danger.TButton", command=on_uninstall)
    b7 = ttk.Button(btns, text="退出", command=root.destroy)
    b1.pack(side=tk.LEFT)
    b2.pack(side=tk.LEFT, padx=(6, 0))
    b3.pack(side=tk.LEFT, padx=(6, 0))
    b4.pack(side=tk.LEFT, padx=(6, 0))
    b5.pack(side=tk.LEFT, padx=(6, 0))
    b6.pack(side=tk.LEFT, padx=(6, 0))
    b7.pack(side=tk.RIGHT)
    action_buttons.extend([b1, b2, b3, b4, b6])

    refresh_status()
    log_safe("就绪。安装后点击「Steam 启动」或直接从 Steam 启动游戏即可自动加载插件。")
    log_safe("提示：在游戏内改完数值后需正常存档才会写入 Steam 云存档。")
    root.mainloop()


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def run_cli(argv: list[str]) -> int:
    import argparse

    ap = argparse.ArgumentParser(description="魔女之泉 3 Re:Fine 修改器管理器 CLI")
    ap.add_argument("--game-dir", default=None)
    ap.add_argument("--install", action="store_true")
    ap.add_argument("--uninstall", action="store_true")
    ap.add_argument("--launch", action="store_true")
    ap.add_argument("--direct", action="store_true", help="直接启动 exe（跳过 Steam 协议）")
    ap.add_argument("--backup-saves", action="store_true")
    ap.add_argument("--backup-dir", default=None)
    a = ap.parse_args(argv)

    if a.backup_saves:
        ok, _dst = do_backup_cloud_saves(backup_root=a.backup_dir)
        return 0 if ok else 1

    d = a.game_dir or find_game_dir()
    if not d:
        print("[x] 未能自动定位游戏目录，请通过 --game-dir 指定")
        return 1

    if a.uninstall:
        return 0 if do_uninstall(d) else 1
    if a.install:
        cfg = load_trainer_cfg(d)
        if not do_install(d, cfg):
            return 1
    if a.launch:
        return 0 if launch_game(d, direct=a.direct) else 1
    return 0


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8", errors="replace")
        except Exception:
            pass
    if len(sys.argv) > 1:
        return run_cli(sys.argv[1:])
    run_gui()
    return 0


if __name__ == "__main__":
    sys.exit(main())
