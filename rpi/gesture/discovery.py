"""PC 허브 자동 찾기.

허브는 2초마다 같은 네트워크에 UDP 신호를 보내요 (포트 5002):
    "SMARTHOME_HUB v1 web=5000 tcp=5001"
이걸 받은 쪽 IP + web 포트가 허브 주소예요. 그래서 config.toml에 hub.url = "auto"로 두면
노트북 IP가 바뀌어도(학교 Wi-Fi, 핫스팟, 랜선 직결) 다시 설정할 필요가 없어요.
"""

from __future__ import annotations

import re
import socket
import time

BEACON_PORT = 5002
_PATTERN = re.compile(r"SMARTHOME_HUB v1 web=(\d+) tcp=(\d+)")


def discover_hub(timeout: float = 5.0, port: int = BEACON_PORT) -> str | None:
    """허브 신호를 기다렸다가 'http://IP:포트'를 돌려줘요. 못 찾으면 None."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    try:
        s.bind(("", port))
    except OSError:
        s.close()
        return None
    s.settimeout(0.5)
    end = time.monotonic() + timeout
    try:
        while time.monotonic() < end:
            try:
                data, (ip, _) = s.recvfrom(256)
            except socket.timeout:
                continue
            m = _PATTERN.match(data.decode("ascii", "ignore").strip())
            if m:
                return f"http://{ip}:{m.group(1)}"
    finally:
        s.close()
    return None


if __name__ == "__main__":
    print(discover_hub() or "허브를 찾지 못했어요 (같은 네트워크인지, 허브가 켜져 있는지 확인)")
