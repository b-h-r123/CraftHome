#!/usr/bin/env bash
# Exercise installer decisions without installing packages, writing system files or using the network.
set -euo pipefail
source deploy/linux/bootstrap.sh

check_target "$installer_version" '0.5.0' true
warning=$(check_target '0.2.0' '' false 2>&1)
[[ $warning == *'缺少新版'* ]]
if check_target '0.2.0' '0.5.0' true; then exit 1; fi
if check_target "$installer_version" '9.0.0' true; then exit 1; fi
if check_target '' '' true; then exit 1; fi
if check_target 'invalid' '' false; then exit 1; fi

local_access=$(show_access '127.0.0.1:5080')
public_access=$(show_access '0.0.0.0:5080')
[[ $local_access == *'http://127.0.0.1:5081'* && $local_access != *'HTTP 未加密'* ]]
[[ $public_access == *'HTTP 未加密'* && $public_access != *'SSH'* ]]

retry_command='sudo bash bootstrap.sh --public'
curl() {
  case "${!#}" in
    https://api.example/asset) [[ $* == *'Accept: application/octet-stream'* ]] ;;
    http://127.0.0.1:5080/healthz) echo "$health" ;;
    *) return 22 ;;
  esac
}
download fixture https://example/unavailable unused https://api.example/asset
if failure=$(download fixture https://example/unavailable unused 2>&1); then exit 1; fi
[[ $failure == *'fixture 下载失败'* && $failure == *"$retry_command"* ]]
health='{"status":"ok","version":"0.2.0"}'
[[ $(running_version) == 0.2.0 ]]
health='{"status":"ok"}'
[[ -z $(running_version) ]]
health='{"status":"error","version":"1.0.0"}'
if running_version; then exit 1; fi
echo 'Installer checks passed.'
