"""RateMonitor: Windows 托盘汇率显示 + 到价提醒 + 自动更新。"""
from __future__ import annotations

import json
import logging
import os
import subprocess
import sys
import tempfile
import threading
import time
from decimal import Decimal, InvalidOperation
from pathlib import Path
from typing import Any, Optional

import requests
from PySide6.QtCore import QObject, QTimer, Qt, Signal
from PySide6.QtGui import QAction, QColor, QFont, QIcon, QPainter, QPixmap
from PySide6.QtWidgets import (
    QApplication,
    QCheckBox,
    QDialog,
    QDialogButtonBox,
    QDoubleSpinBox,
    QFormLayout,
    QLabel,
    QLineEdit,
    QMenu,
    QMessageBox,
    QSpinBox,
    QSystemTrayIcon,
    QVBoxLayout,
    QWidget,
)

from version import __version__

APP_NAME = "RateMonitor"
GITHUB_REPO = "javaoraspx/rate"
GITHUB_LATEST = f"https://api.github.com/repos/{GITHUB_REPO}/releases/latest"
SETTINGS_DIR = Path(os.getenv("APPDATA") or Path.home()) / APP_NAME
SETTINGS_FILE = SETTINGS_DIR / "settings.json"
LOG_FILE = SETTINGS_DIR / "app.log"

DEFAULTS: dict[str, Any] = {
    "server_url": "",
    "token": "",
    "pair": "USD_CNY",
    "target_rate": 0.0,
    "poll_interval": 10,
    "alert_cooldown": 1800,
    "check_updates": True,
    "skipped_version": "",
}

log = logging.getLogger(APP_NAME)


def setup_logging() -> None:
    SETTINGS_DIR.mkdir(parents=True, exist_ok=True)
    handler = logging.FileHandler(LOG_FILE, encoding="utf-8")
    handler.setFormatter(logging.Formatter("%(asctime)s [%(levelname)s] %(message)s"))
    log.setLevel(logging.INFO)
    log.addHandler(handler)
    log.propagate = False


def load_settings() -> dict[str, Any]:
    data = dict(DEFAULTS)
    if SETTINGS_FILE.exists():
        try:
            data.update(json.loads(SETTINGS_FILE.read_text(encoding="utf-8")))
        except Exception:  # noqa: BLE001 - 配置损坏时回退默认值
            log.exception("读取配置失败，使用默认值")
    return data


def save_settings(data: dict[str, Any]) -> None:
    SETTINGS_DIR.mkdir(parents=True, exist_ok=True)
    temporary = SETTINGS_FILE.with_suffix(".tmp")
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    temporary.replace(SETTINGS_FILE)


def version_tuple(value: str) -> tuple[int, ...]:
    parts = []
    for piece in str(value).strip().lstrip("v").split("."):
        try:
            parts.append(int("".join(ch for ch in piece if ch.isdigit()) or "0"))
        except ValueError:
            parts.append(0)
    return tuple(parts) or (0,)


def render_icon(text: str, color: str = "#0f172a") -> QIcon:
    size = 64
    pixmap = QPixmap(size, size)
    pixmap.fill(Qt.GlobalColor.transparent)
    painter = QPainter(pixmap)
    painter.setRenderHint(QPainter.RenderHint.Antialiasing)
    painter.setPen(Qt.PenStyle.NoPen)
    painter.setBrush(QColor(color))
    painter.drawRoundedRect(0, 0, size, size, 14, 14)
    painter.setPen(QColor("#e5e7eb"))
    painter.setFont(QFont("Segoe UI", 18, QFont.Weight.Bold))
    painter.drawText(pixmap.rect(), Qt.AlignmentFlag.AlignCenter, text[:4])
    painter.end()
    return QIcon(pixmap)


class Bridge(QObject):
    rate_ready = Signal(dict)
    rate_error = Signal(str)
    update_ready = Signal(dict)
    update_none = Signal(str)
    update_error = Signal(str)
    download_done = Signal(str)


class AlertPopup(QWidget):
    def __init__(self, title: str, message: str):
        super().__init__(None, Qt.WindowType.Tool | Qt.WindowType.WindowStaysOnTopHint)
        self.setWindowTitle(title)
        self.setStyleSheet(
            "QWidget{background:#111827;color:#e5e7eb;}"
            "QLabel{color:#e5e7eb;}"
        )
        layout = QVBoxLayout(self)
        heading = QLabel(title)
        heading.setStyleSheet("font-size:16px;font-weight:700;color:#fbbf24;")
        body = QLabel(message)
        body.setStyleSheet("font-size:14px;")
        body.setWordWrap(True)
        layout.addWidget(heading)
        layout.addWidget(body)
        self.setFixedWidth(360)
        self.adjustSize()
        screen = QApplication.primaryScreen().availableGeometry()
        self.move(screen.right() - self.width() - 24, screen.bottom() - self.height() - 80)
        QTimer.singleShot(15000, self.close)


class SettingsDialog(QDialog):
    def __init__(self, settings: dict[str, Any]):
        super().__init__(None)
        self.setWindowTitle("RateMonitor 设置")
        self.setMinimumWidth(460)
        form = QFormLayout(self)

        self.server_url = QLineEdit(settings.get("server_url", ""))
        self.server_url.setPlaceholderText("http://192.168.1.10:8000")
        self.token = QLineEdit(settings.get("token", ""))
        self.token.setEchoMode(QLineEdit.EchoMode.Password)
        self.pair = QLineEdit(settings.get("pair", "USD_CNY"))
        self.pair.setPlaceholderText("USD_CNY")

        self.target = QDoubleSpinBox()
        self.target.setDecimals(6)
        self.target.setRange(0, 9999)
        self.target.setSingleStep(0.0001)
        self.target.setValue(float(settings.get("target_rate") or 0))

        self.poll = QSpinBox()
        self.poll.setRange(3, 3600)
        self.poll.setSuffix(" 秒")
        self.poll.setValue(int(settings.get("poll_interval") or 10))

        self.cooldown = QSpinBox()
        self.cooldown.setRange(60, 86400)
        self.cooldown.setSuffix(" 秒")
        self.cooldown.setValue(int(settings.get("alert_cooldown") or 1800))

        self.check_updates = QCheckBox("启动时检查更新")
        self.check_updates.setChecked(bool(settings.get("check_updates", True)))

        form.addRow("NAS 服务地址", self.server_url)
        form.addRow("上传 Token", self.token)
        form.addRow("币种对", self.pair)
        form.addRow("目标汇率（0 = 不提醒）", self.target)
        form.addRow("轮询间隔", self.poll)
        form.addRow("提醒冷却", self.cooldown)
        form.addRow("", self.check_updates)

        hint = QLabel("Token 与服务端 INGEST_TOKEN 一致；目标汇率大于 0 时，当前价 ≥ 目标价会弹出提醒。")
        hint.setWordWrap(True)
        hint.setStyleSheet("color:#6b7280;")
        form.addRow(hint)

        buttons = QDialogButtonBox(
            QDialogButtonBox.StandardButton.Save | QDialogButtonBox.StandardButton.Cancel
        )
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        form.addRow(buttons)

    def values(self) -> dict[str, Any]:
        return {
            "server_url": self.server_url.text().strip().rstrip("/"),
            "token": self.token.text().strip(),
            "pair": (self.pair.text().strip() or "USD_CNY").upper(),
            "target_rate": float(self.target.value()),
            "poll_interval": int(self.poll.value()),
            "alert_cooldown": int(self.cooldown.value()),
            "check_updates": self.check_updates.isChecked(),
        }


class RateMonitorApp(QObject):
    def __init__(self, app: QApplication):
        super().__init__()
        self.app = app
        self.settings = load_settings()
        self.current_rate: Optional[Decimal] = None
        self.current_meta: dict[str, Any] = {}
        self.last_alert_at = 0.0
        self.alerted = False
        self.polling = False
        self.update_busy = False
        self.popup: Optional[AlertPopup] = None

        self.bridge = Bridge()
        self.bridge.rate_ready.connect(self.on_rate)
        self.bridge.rate_error.connect(self.on_error)
        self.bridge.update_ready.connect(self.on_update_ready)
        self.bridge.update_none.connect(self.on_update_none)
        self.bridge.update_error.connect(self.on_update_error)
        self.bridge.download_done.connect(self.on_download_done)

        self.tray = QSystemTrayIcon(render_icon("--"), app)
        self.tray.setToolTip("RateMonitor")
        self.tray.setContextMenu(self.build_menu())
        self.tray.show()

        self.poll_timer = QTimer()
        self.poll_timer.timeout.connect(self.poll_once)
        self.update_timer = QTimer()
        self.update_timer.timeout.connect(lambda: self.check_updates(manual=False))
        self.apply_settings()

        QTimer.singleShot(600, self.poll_once)
        QTimer.singleShot(2500, lambda: self.check_updates(manual=False))
        if not self.settings.get("server_url") or not self.settings.get("token"):
            QTimer.singleShot(900, self.open_settings)

    def build_menu(self) -> QMenu:
        menu = QMenu()

        def add(text: str, callback) -> QAction:
            action = QAction(text, menu)
            action.triggered.connect(lambda _checked=False, cb=callback: cb())
            menu.addAction(action)
            return action

        self.rate_action = QAction("当前汇率：--", menu)
        self.rate_action.setEnabled(False)
        menu.addAction(self.rate_action)
        self.target_action = QAction("目标汇率：未设置", menu)
        self.target_action.setEnabled(False)
        menu.addAction(self.target_action)
        menu.addSeparator()
        add("设置…", self.open_settings)
        add("立即刷新", self.poll_once)
        add("检查更新", lambda: self.check_updates(manual=True))
        add("打开日志目录", self.open_logs)
        menu.addSeparator()
        add("退出", self.quit)
        return menu

    def apply_settings(self) -> None:
        interval = max(3, int(self.settings.get("poll_interval") or 10))
        self.poll_timer.start(interval * 1000)
        self.update_timer.start(24 * 60 * 60 * 1000)
        target = float(self.settings.get("target_rate") or 0)
        self.target_action.setText(f"目标汇率：{target:.4f}" if target > 0 else "目标汇率：未设置")

    def open_logs(self) -> None:
        SETTINGS_DIR.mkdir(parents=True, exist_ok=True)
        os.startfile(str(SETTINGS_DIR))  # type: ignore[attr-defined]

    def open_settings(self) -> None:
        dialog = SettingsDialog(self.settings)
        if dialog.exec() == QDialog.DialogCode.Accepted:
            self.settings.update(dialog.values())
            save_settings(self.settings)
            self.apply_settings()
            self.poll_once()

    def poll_once(self) -> None:
        if self.polling:
            return
        if not self.settings.get("server_url") or not self.settings.get("token"):
            self.rate_action.setText("当前汇率：未配置")
            self.tray.setToolTip("RateMonitor：请先设置服务地址和 Token")
            return
        self.polling = True
        threading.Thread(target=self.poll_worker, args=(dict(self.settings),), daemon=True).start()

    def poll_worker(self, settings: dict[str, Any]) -> None:
        base = str(settings.get("server_url", "")).rstrip("/")
        try:
            response = requests.get(
                f"{base}/latest",
                params={"pair": settings.get("pair", "USD_CNY")},
                headers={"Authorization": f"Bearer {settings.get('token', '')}"},
                timeout=8,
            )
            if response.status_code == 404:
                raise RuntimeError("服务端还没有该币种对的数据")
            response.raise_for_status()
            self.bridge.rate_ready.emit(response.json())
        except Exception as exc:  # noqa: BLE001 - 网络异常只更新托盘，不退出
            self.bridge.rate_error.emit(str(exc))
        finally:
            self.polling = False

    def on_rate(self, data: dict[str, Any]) -> None:
        try:
            rate = Decimal(str(data.get("rate")))
        except (InvalidOperation, TypeError):
            self.on_error("服务端返回的汇率格式不正确")
            return
        self.current_rate = rate
        self.current_meta = data
        pair = str(data.get("pair") or self.settings.get("pair") or "USD_CNY")
        age = data.get("age_seconds", "?")
        target = float(self.settings.get("target_rate") or 0)

        self.tray.setIcon(render_icon(f"{rate:.2f}"))
        self.rate_action.setText(f"当前汇率：{pair} {rate}")
        self.target_action.setText(f"目标汇率：{target:.4f}" if target > 0 else "目标汇率：未设置")
        self.tray.setToolTip(f"{pair} {rate} · 目标 {target:.4f} · {age}s 前" if target > 0 else f"{pair} {rate} · {age}s 前")
        self.maybe_alert(rate, pair, target)

    def maybe_alert(self, rate: Decimal, pair: str, target: float) -> None:
        if target <= 0:
            self.alerted = False
            return
        target_decimal = Decimal(str(target))
        if rate < target_decimal:
            self.alerted = False
            return
        now = time.time()
        cooldown = max(60, int(self.settings.get("alert_cooldown") or 1800))
        if self.alerted and now - self.last_alert_at < cooldown:
            return
        self.alerted = True
        self.last_alert_at = now
        message = f"{pair} 当前 {rate}，已达到目标 {target_decimal}\n请打开 PingPong 查看并处理。"
        log.info("触发到价提醒：%s", message.replace("\n", " "))
        self.tray.showMessage(
            "汇率到价提醒",
            message,
            QSystemTrayIcon.MessageIcon.Warning,
            10000,
        )
        self.popup = AlertPopup("汇率到价提醒", message)
        self.popup.show()

    def on_error(self, message: str) -> None:
        self.tray.setIcon(render_icon("!", "#7f1d1d"))
        self.rate_action.setText("当前汇率：读取失败")
        self.tray.setToolTip(f"RateMonitor：{message}")
        log.warning("读取汇率失败：%s", message)

    def check_updates(self, manual: bool = False) -> None:
        if self.update_busy:
            if manual:
                self.tray.showMessage("RateMonitor", "正在检查更新，请稍候…", QSystemTrayIcon.MessageIcon.Information, 3000)
            return
        self.update_busy = True
        threading.Thread(target=self.update_worker, args=(manual,), daemon=True).start()

    def update_worker(self, manual: bool) -> None:
        try:
            response = requests.get(
                GITHUB_LATEST,
                headers={
                    "Accept": "application/vnd.github+json",
                    "User-Agent": f"RateMonitor/{__version__}",
                },
                timeout=10,
            )
            if response.status_code != 200:
                raise RuntimeError(f"GitHub API HTTP {response.status_code}")
            release = response.json()
            tag = str(release.get("tag_name") or "").lstrip("v")
            if not tag:
                raise RuntimeError("release 缺少 tag_name")
            if version_tuple(tag) <= version_tuple(__version__):
                if manual:
                    self.bridge.update_none.emit(f"已是最新版本 v{__version__}")
                return
            asset = next(
                (
                    item
                    for item in release.get("assets", [])
                    if str(item.get("name", "")).startswith("RateMonitor-Setup-v")
                    and str(item.get("name", "")).endswith(".exe")
                ),
                None,
            )
            if not asset:
                raise RuntimeError("最新 release 中没有找到安装包")
            self.bridge.update_ready.emit(
                {"version": tag, "asset": asset, "notes": release.get("body") or ""}
            )
        except Exception as exc:  # noqa: BLE001
            if manual:
                self.bridge.update_error.emit(str(exc))
            else:
                log.info("自动检查更新失败：%s", exc)
        finally:
            self.update_busy = False

    def on_update_none(self, message: str) -> None:
        self.tray.showMessage("RateMonitor", message, QSystemTrayIcon.MessageIcon.Information, 4000)

    def on_update_error(self, message: str) -> None:
        QMessageBox.warning(None, "检查更新失败", message)

    def on_update_ready(self, info: dict[str, Any]) -> None:
        version = str(info.get("version"))
        if version == str(self.settings.get("skipped_version") or ""):
            return
        answer = QMessageBox.question(
            None,
            "发现新版本",
            f"发现 RateMonitor v{version}，是否下载并安装？",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.Yes,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        self.tray.showMessage("RateMonitor", f"正在下载 v{version}…", QSystemTrayIcon.MessageIcon.Information, 4000)
        threading.Thread(target=self.download_worker, args=(info,), daemon=True).start()

    def download_worker(self, info: dict[str, Any]) -> None:
        try:
            asset = info["asset"]
            version = str(info["version"])
            target = Path(tempfile.gettempdir()) / f"RateMonitor-Setup-v{version}.exe"
            with requests.get(asset["browser_download_url"], stream=True, timeout=120) as response:
                response.raise_for_status()
                with open(target, "wb") as handle:
                    for chunk in response.iter_content(chunk_size=256 * 1024):
                        if chunk:
                            handle.write(chunk)
            self.bridge.download_done.emit(str(target))
        except Exception as exc:  # noqa: BLE001
            self.bridge.update_error.emit(f"下载安装包失败：{exc}")

    def on_download_done(self, path: str) -> None:
        answer = QMessageBox.question(
            None,
            "下载完成",
            "安装包已下载完成，立即安装？安装程序会自动关闭当前程序。",
            QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
            QMessageBox.StandardButton.Yes,
        )
        if answer != QMessageBox.StandardButton.Yes:
            return
        try:
            subprocess.Popen([path, "/SILENT", "/NORESTART"], close_fds=True)
        except Exception as exc:  # noqa: BLE001
            QMessageBox.critical(None, "启动安装程序失败", str(exc))
            return
        self.quit()

    def quit(self) -> None:
        self.poll_timer.stop()
        self.update_timer.stop()
        self.tray.hide()
        self.app.quit()


def main() -> int:
    setup_logging()
    app = QApplication(sys.argv)
    app.setApplicationName(APP_NAME)
    app.setApplicationVersion(__version__)
    app.setQuitOnLastWindowClosed(False)

    if not QSystemTrayIcon.isSystemTrayAvailable():
        QMessageBox.critical(None, APP_NAME, "当前系统托盘不可用，程序无法启动。")
        return 1

    monitor = RateMonitorApp(app)  # noqa: F841 - 保持引用直到 app.exec 返回
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
