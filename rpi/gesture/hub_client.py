"""PC 허브로 명령을 보내는 클라이언트.

카메라 루프가 네트워크 때문에 멈추지 않게 별도 스레드에서 보내요.
POST /api/devices/{device}  {"action": "...", "value": ...}  헤더 X-Source: gesture
허브는 ESP32의 ACK를 받으면 응답해요 (docs/protocol.md).

base_url이 "auto"면 허브가 2초마다 보내는 UDP 신호로 주소를 스스로 찾아요 (discovery.py).
연결이 끊기면 다음 요청 때 다시 찾아요. 노트북 IP가 바뀌어도 설정을 안 고쳐도 돼요.
"""

from __future__ import annotations

import queue
import threading
from typing import Callable

import requests

from discovery import discover_hub

ResultCallback = Callable[[dict], None]


class HubClient:
    def __init__(self, base_url: str, timeout_s: float = 4.0, source: str = "gesture", dry_run: bool = False):
        self.auto = base_url.strip().lower() == "auto"
        self.base_url: str | None = None if self.auto else base_url.rstrip("/")
        self.timeout_s = timeout_s
        self.source = source
        self.dry_run = dry_run
        self._session = requests.Session()
        self._find_lock = threading.Lock()
        self._queue: queue.Queue = queue.Queue()
        self._thread = threading.Thread(target=self._worker, name="hub-client", daemon=True)
        self._thread.start()

    # ───────── 허브 주소 ─────────

    def url(self, wait_s: float = 3.0) -> str | None:
        """허브 주소. auto 모드면 신호를 최대 wait_s초 기다려 찾아요."""
        if self.base_url or not self.auto:
            return self.base_url
        with self._find_lock:
            if not self.base_url:
                found = discover_hub(timeout=wait_s)
                if found:
                    self.base_url = found
                    print(f"허브 찾음: {found}", flush=True)
        return self.base_url

    def _lost(self) -> None:
        if self.auto:
            self.base_url = None  # 다음 요청 때 다시 찾기

    # ───────── 보내기 ─────────

    def send(self, device: str, action: str, value: int | None = None, on_result: ResultCallback | None = None) -> None:
        self._queue.put((device, action, value, on_result))

    def send_sync(self, device: str, action: str, value: int | None = None) -> dict:
        return self._post(device, action, value)

    def send_effect(self, name: str) -> None:
        """특수 효과를 허브에 알려요 (대시보드 전체 화면 연출 + 설정에 따라 집 연출). 기다리지 않아요."""
        if self.dry_run:
            return
        threading.Thread(target=self._request, args=("POST", f"/api/effects/{name}"), name="hub-effect", daemon=True).start()

    def send_briefing(self) -> None:
        """브리핑 요청: 허브가 일정+날씨를 묶어서 대시보드에 띄우고 읽어줘요. 기다리지 않아요."""
        if self.dry_run:
            return
        threading.Thread(target=self._request, args=("POST", "/api/briefing"), name="hub-briefing", daemon=True).start()

    def register_camera(self, port: int) -> bool:
        """'내 카메라 미리보기는 이 포트예요'를 허브에 알려요. 허브는 보낸 쪽 IP로 주소를 만들어요."""
        r = self._request("POST", "/api/camera/register", {"port": port})
        return bool(r and r.get("ok"))

    def state(self) -> dict | None:
        return self._request("GET", "/api/state")

    def close(self) -> None:
        self._queue.put(None)
        self._thread.join(timeout=self.timeout_s + 1)

    # ───────── 내부 ─────────

    def _worker(self) -> None:
        while True:
            item = self._queue.get()
            if item is None:
                return
            device, action, value, on_result = item
            result = self._post(device, action, value)
            if on_result:
                on_result(result)

    def _request(self, method: str, path: str, body: dict | None = None) -> dict | None:
        base = self.url()
        if not base:
            return None
        try:
            r = self._session.request(method, base + path, json=body, headers={"X-Source": self.source}, timeout=self.timeout_s)
            return r.json()
        except requests.RequestException:
            self._lost()
            return None
        except ValueError:
            return None

    def _post(self, device: str, action: str, value: int | None) -> dict:
        if self.dry_run:
            return {"ok": True, "device": device.upper(), "state": f"(dry-run) {action}", "ms": 0}
        base = self.url()
        if not base:
            return {"ok": False, "device": device.upper(), "error": "허브를 찾는 중이에요 (같은 네트워크인지, 허브가 켜져 있는지 확인)"}
        body: dict = {"action": action}
        if value is not None:
            body["value"] = value
        try:
            r = self._session.post(f"{base}/api/devices/{device}", json=body, headers={"X-Source": self.source}, timeout=self.timeout_s)
            return r.json()
        except requests.RequestException as e:
            self._lost()
            return {"ok": False, "device": device.upper(), "error": f"허브에 연결할 수 없어요 ({e.__class__.__name__})"}
        except ValueError:
            return {"ok": False, "device": device.upper(), "error": "허브 응답을 읽을 수 없어요"}
