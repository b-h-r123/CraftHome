#!/usr/bin/env bash
set -euo pipefail
umask 077
installer_version=0.6.0
version_pattern='^[0-9]+\.[0-9]+\.[0-9]+$'

download() {
  local component=$1 url=$2 file=$3 backup=${4:-}
  local options=(--fail --silent --show-error --location --proto '=https' --connect-timeout 15 --max-time 300 --retry 3 -o "$file")
  echo "正在下载 $component …"
  if curl "${options[@]}" "$url"; then return 0; fi
  if [[ -n $backup ]]; then
    echo "$component 主下载地址暂不可用，正在尝试同一发行文件的 GitHub API。"
    if curl "${options[@]}" -H 'Accept: application/octet-stream' "$backup"; then return 0; fi
  fi
  echo "$component 下载失败。尚未替换 CraftHome 或 MCSManager。请检查服务器网络后重试。" >&2
  echo "重试命令：$retry_command" >&2
  return 1
}

package_version() {
  local file="$1/CraftHome.Web.deps.json"
  [[ -s $file ]] || return 0
  local version
  version=$(python3 -c 'import json,sys
names=json.load(open(sys.argv[1]))["libraries"]
print(next((n.split("/")[1] for n in names if n.startswith("CraftHome.Web/")), ""))' "$file")
  # Older builds left the SDK's default 1.0.0 in the manifest.
  if [[ $version == 1.0.0 ]] && ! grep -q '^installer_version=' "$1/deploy/linux/bootstrap.sh" 2>/dev/null; then return 0; fi
  echo "$version"
}

running_version() {
  curl --noproxy '*' --fail --silent --max-time 3 http://127.0.0.1:5080/healthz |
    python3 -c 'import json,sys
try: data=json.load(sys.stdin)
except ValueError: sys.exit(1)
if not isinstance(data,dict) or data.get("status")!="ok": sys.exit(1)
print(data.get("version") or "")'
}

check_target() {
  local target=$1 current=$2 installed=$3
  [[ $target =~ $version_pattern ]] || { echo '无法确认目标版本。请提供带版本标识的正式包。' >&2; return 1; }
  echo "安装目标：CraftHome v$target"
  if dpkg --compare-versions "$target" lt "$installer_version"; then
    echo "注意：目标包早于本安装器对应的 v$installer_version，缺少新版开服与管理功能。" >&2
    if [[ $installed == true ]]; then
      echo "已停止升级，现有程序未替换。请使用 v$installer_version 或更新的自备包，或等待新版发布。" >&2
      return 1
    fi
  fi
  if [[ $current =~ $version_pattern ]] && dpkg --compare-versions "$target" lt "$current"; then
    echo "现有版本 v$current 更高，已阻止降级。" >&2
    return 1
  fi
}

show_access() {
  case "$1" in
    0.0.0.0:5080)
      echo '管理入口 http://服务器公网IP:5080。请仅向管理者放行云安全组 TCP 5080，公网 HTTP 未加密。' ;;
    127.0.0.1:5080)
      echo '控制台仅监听本机。在你的电脑上执行 ssh -N -L 5081:127.0.0.1:5080 用户名@服务器公网IP'
      echo '保持 SSH 连接，打开 http://127.0.0.1:5081。' ;;
    *) echo '未识别到默认监听地址。请执行 sudo ss -lntp 查看控制台实际入口。' ;;
  esac
}

if [[ ${BASH_SOURCE[0]} != "$0" ]]; then return 0; fi
[[ $EUID -eq 0 ]] || { echo '请使用 sudo bash bootstrap.sh [发行包] [--upgrade|--check]' >&2; exit 1; }
printf -v retry_command ' %q' "$0" "$@"
retry_command="sudo bash$retry_command"
upgrade=false
check=false
public=false
archive=''
for argument in "$@"; do
  case "$argument" in
    --upgrade) upgrade=true ;;
    --check) check=true ;;
    --public) public=true ;;
    --*) echo "未知选项：$argument" >&2; exit 1 ;;
    *) archive=$(realpath "$argument") ;;
  esac
done
. /etc/os-release
[[ ${ID:-} == ubuntu && ${VERSION_ID:-} == 24.04 && $(uname -m) == x86_64 ]] || {
  echo '本轮一键安装支持 Ubuntu 24.04 x86_64。' >&2; exit 1;
}
echo "系统：$PRETTY_NAME / $(uname -m)"
free -m
df -h /
java_binary=/usr/bin/java
if [[ -x /usr/lib/jvm/java-21-openjdk-amd64/bin/java ]]; then
  java_binary=/usr/lib/jvm/java-21-openjdk-amd64/bin/java
fi
if [[ $check == true ]]; then
  [[ -x $java_binary ]] && "$java_binary" -version 2>&1 | head -n 3 || true
  systemctl is-active crafthome mcsm-web mcsm-daemon || true
  if command -v curl >/dev/null && command -v python3 >/dev/null && actual=$(running_version) && [[ $actual =~ $version_pattern ]]; then
    echo "控制台运行版本：v$actual"
    show_access "$(ss -ltnH 'sport = :5080' | awk '{print $4}')"
  fi
  echo '检测完成；未修改服务或文件。'
  exit 0
fi
installed=false
if [[ -e /opt/crafthome/CraftHome.Web ]]; then installed=true; fi
if [[ $installed == true && $upgrade != true ]]; then
  echo '控制台已安装。请添加 --upgrade 升级并保留数据，或使用 --check 仅检查。' >&2
  exit 1
fi
if [[ -e /opt/mcsmanager && ! -f /opt/mcsmanager/web/app.js ]]; then
  echo '/opt/mcsmanager 已存在但不是支持的布局，请先检查，安装器没有覆盖它。' >&2; exit 1
fi
stage=$(mktemp -d /tmp/crafthome-install.XXXXXXXX)
cleanup() { case "$stage" in /tmp/crafthome-install.*) rm -rf -- "$stage" ;; esac; }
trap cleanup EXIT
packages=()
for tool in curl tar python3; do command -v "$tool" >/dev/null || packages+=("$tool"); done
command -v xz >/dev/null || packages+=(xz-utils)
[[ -s /etc/ssl/certs/ca-certificates.crt ]] || packages+=(ca-certificates)
if [[ ! -x $java_binary ]] || ! "$java_binary" -version 2>&1 | grep -Eq 'version "(2[1-9]|[3-9][0-9])'; then
  packages+=(openjdk-21-jre-headless)
fi
if [[ ${#packages[@]} -gt 0 ]]; then
  apt-get update
  DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends "${packages[@]}"
fi
current=''
target=''
if [[ $installed == true ]]; then
  current=$(running_version || true)
  if [[ ! $current =~ $version_pattern ]]; then current=$(package_version /opt/crafthome); fi
fi
if [[ -z $archive ]]; then
  download 'CraftHome 正式版本信息' 'https://api.github.com/repos/b-h-r123/CraftHome/releases/latest' "$stage/release.json"
  target=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["tag_name"].removeprefix("v"))' "$stage/release.json")
  check_target "$target" "$current" "$installed"
  release="https://github.com/b-h-r123/CraftHome/releases/download/v$target"
  download "CraftHome v$target" "$release/crafthome-linux-x64.tar.gz" "$stage/crafthome-linux-x64.tar.gz"
  download 'CraftHome 校验文件' "$release/SHA256SUMS" "$stage/SHA256SUMS"
  expected=$(awk '$2 == "crafthome-linux-x64.tar.gz" {print $1}' "$stage/SHA256SUMS")
  [[ $expected =~ ^[a-f0-9]{64}$ ]] || { echo '发行包缺少有效 SHA-256。' >&2; exit 1; }
  printf '%s  %s\n' "$expected" "$stage/crafthome-linux-x64.tar.gz" | sha256sum -c -
  archive="$stage/crafthome-linux-x64.tar.gz"
fi
python3 - "$archive" "$stage/package" <<'PY'
import pathlib,sys,tarfile
target=pathlib.Path(sys.argv[2]);target.mkdir()
with tarfile.open(sys.argv[1]) as archive:
    archive.extractall(target,filter='data')
PY
test -f "$stage/package/deploy/linux/initialize-engine.py"
test -f "$stage/package/CraftHome.Web.dll"
package=$(package_version "$stage/package")
if [[ -z $target ]]; then
  target=$package
  if [[ -z $target && $installed == false ]]; then
    echo '自备包未标明版本，将在启动后核对。'
  else
    check_target "$target" "$current" "$installed"
  fi
elif [[ -n $package && $package != "$target" ]]; then
  echo '发行标签与程序包版本不一致，已停止安装。' >&2
  exit 1
fi
if [[ ! -f /opt/mcsmanager/web/app.js ]]; then
  for port in 23333 24444; do
    if ss -lntH | awk '{print $4}' | grep -Eq ":${port}$"; then
      echo "端口 $port 已占用，未安装第二套引擎。" >&2; exit 1
    fi
  done
  node_version='22.23.4'
  download "Node.js $node_version" "https://nodejs.org/dist/v${node_version}/node-v${node_version}-linux-x64.tar.xz" "$stage/node.tar.xz"
  download 'MCSManager 10.22.0' 'https://github.com/MCSManager/MCSManager/releases/download/v10.22.0/mcsmanager_linux_release.tar.gz' \
    "$stage/mcsm.tar.gz" 'https://api.github.com/repos/MCSManager/MCSManager/releases/assets/681790659'
  printf '%s  %s\n' '1805bcd35e6815559bd2eb97db438d3fdb0eb3a5e6a977b7c1badca76337e9ce' "$stage/node.tar.xz" '8023de68b6f4d0e2a8856fed91f329a5dfeeff072da0bf721371d8e0d1ee6052' "$stage/mcsm.tar.gz" | sha256sum -c -
  id mcsm >/dev/null 2>&1 || useradd --system --home /opt/mcsmanager --shell /usr/sbin/nologin mcsm
  install -d -m 0755 /opt/mcsmanager/runtime
  tar -xf "$stage/node.tar.xz" -C /opt/mcsmanager/runtime
  tar -xzf "$stage/mcsm.tar.gz" -C /opt/mcsmanager --strip-components=1
  mkdir -p /opt/mcsmanager/web/data/SystemConfig /opt/mcsmanager/daemon/data/Config
  python3 - <<'PY'
import json,pathlib,secrets
root=pathlib.Path('/opt/mcsmanager')
(root/'web/data/SystemConfig/config.json').write_text(json.dumps({'httpIp':'127.0.0.1','httpPort':23333,'enableApiKey':'ONLY_ADMIN','language':'zh_cn','dataPlane':'proxy'}))
(root/'daemon/data/Config/global.json').write_text(json.dumps({'ip':'127.0.0.1','port':24444,'key':secrets.token_hex(24),'language':'zh_cn'}))
PY
  chmod +x /opt/mcsmanager/daemon/lib/pty_linux_x64 /opt/mcsmanager/daemon/lib/file_zip_linux_x64 /opt/mcsmanager/daemon/lib/7z_linux_x64
  chown -R mcsm:mcsm /opt/mcsmanager
  for component in web daemon; do
    cat > "/etc/systemd/system/mcsm-${component}.service" <<EOF
[Unit]
Description=MCSManager ${component} for CraftHome
After=network.target
[Service]
Type=simple
User=mcsm
Group=mcsm
WorkingDirectory=/opt/mcsmanager/${component}
ExecStart=/opt/mcsmanager/runtime/node-v${node_version}-linux-x64/bin/node --max-old-space-size=192 app.js
Restart=on-failure
RestartSec=5
TimeoutStopSec=60
UMask=0077
NoNewPrivileges=true
ProtectSystem=full
ProtectHome=true
[Install]
WantedBy=multi-user.target
EOF
  done
  systemctl daemon-reload
  systemctl enable --now mcsm-daemon mcsm-web
else
  echo '检测到已有 MCSManager，保留程序、账号与实例。'
fi
if [[ $installed == true ]]; then
  install -d -m 0700 /var/backups/crafthome
  tar -czf "/var/backups/crafthome/program-$(date +%Y%m%d%H%M%S).tar.gz" -C /opt/crafthome .
  systemctl stop crafthome
  tar -xzf "$archive" -C /opt/crafthome
  chmod 0755 /opt/crafthome/CraftHome.Web
  chown -R root:root /opt/crafthome
  systemctl start crafthome
else
  bash "$stage/package/deploy/linux/install.sh" "$archive" >/dev/null
fi
python3 "$stage/package/deploy/linux/initialize-engine.py"
systemctl restart crafthome
if [[ $public == true ]]; then bash "$stage/package/deploy/linux/enable-public-access.sh" >/dev/null; fi
for attempt in {1..60}; do
  if actual=$(running_version) && systemctl is-active --quiet crafthome; then
    if [[ ! $actual =~ $version_pattern || ( -n $target && $actual != "$target" ) ]]; then
      echo "控制台版本核对失败。目标 ${target:-未知}，实际 ${actual:-未知}。请检查 sudo systemctl status crafthome。" >&2
      exit 1
    fi
    echo "已安装并启动 CraftHome v$actual。"
    show_access "$(ss -ltnH 'sport = :5080' | awk '{print $4}')"
    if [[ $installed == true ]]; then
      echo '请继续使用原服主账号和密码。'
    else
      echo '默认登录邮箱：owner@crafthome.local'
      echo '初始密码请在服务器执行 sudo cat /var/lib/crafthome/first-login.txt 查看。'
    fi
    echo '管理入口仅供服主使用。安装器不会更改游戏端口规则。请在确认登录保护后，按面板显示的实际游戏端口检查防火墙与云安全组。'
    exit 0
  fi
  sleep 1
done
echo '控制台健康检查未通过。请执行 sudo journalctl -u crafthome -n 50 --no-pager 查看原因。' >&2
exit 1
