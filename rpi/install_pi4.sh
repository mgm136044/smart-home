#!/usr/bin/env bash
# 라즈베리파이 제스처 앱 설치 + 부팅 시 자동 실행 (처음 한 번만)
#   git clone https://github.com/mgm136044/smart-home ~/smart-home
#   bash ~/smart-home/rpi/install_pi4.sh
#
# Raspberry Pi 4는 최신 mediapipe가 안 돌아서(CPU 명령어 문제) Python 3.12 + mediapipe 0.10.18을 써요.
# 끝나면 부팅할 때마다 자동으로 켜지고, 허브는 같은 네트워크에서 스스로 찾아요(hub.url = "auto").
set -euo pipefail
cd "$(dirname "$0")"
RPI_DIR="$(pwd)"

echo "== 1/5 시스템 패키지"
sudo apt-get update -qq
sudo apt-get install -y -qq libgl1 v4l-utils curl >/dev/null

echo "== 2/5 uv (Python 설치 도구)"
if ! command -v uv >/dev/null 2>&1 && [ ! -x "$HOME/.local/bin/uv" ]; then
  curl -LsSf https://astral.sh/uv/install.sh | sh
fi
UV="$(command -v uv || echo "$HOME/.local/bin/uv")"

echo "== 3/5 Python 3.12 가상환경 + mediapipe 0.10.18"
"$UV" python install 3.12
if ! .venv/bin/python -c 'import sys; sys.exit(0 if sys.version_info[:2] == (3, 12) else 1)' 2>/dev/null; then
  rm -rf .venv
  "$UV" venv -p 3.12 .venv
fi
"$UV" pip install -p .venv/bin/python -r gesture/requirements-pi4.txt

echo "== 4/5 제스처 모델 내려받기 + 테스트"
(cd gesture && ../.venv/bin/python -c "from recognizer import ensure_model; ensure_model('models/gesture_recognizer.task')" 2>/dev/null)
(cd gesture && ../.venv/bin/python -m unittest discover -s tests 2>&1 | tail -n 1)

echo "== 5/5 부팅 시 자동 실행 (systemd)"
sed -e "s#__USER__#$USER#g" -e "s#__RPI_DIR__#$RPI_DIR#g" smarthome-gesture.service \
  | sudo tee /etc/systemd/system/smarthome-gesture.service >/dev/null
sudo systemctl daemon-reload
sudo systemctl enable --now smarthome-gesture
sleep 3
systemctl --no-pager --lines=0 status smarthome-gesture | head -n 3

echo ""
echo "완료! 로그 보기:  journalctl -u smarthome-gesture -f"
echo "카메라 미리보기:  http://$(hostname -I | awk '{print $1}'):8080  (PC 허브 대시보드에도 자동으로 떠요)"
