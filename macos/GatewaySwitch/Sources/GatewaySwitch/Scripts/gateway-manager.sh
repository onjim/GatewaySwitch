#!/bin/bash
# Gateway Manager for macOS
# Handles network gateway and DNS switching

set -e

CONFIG_DIR="${GATEWAY_SWITCH_CONFIG_DIR:-$HOME/Library/Application Support/GatewaySwitch}"
CONFIG_FILE="$CONFIG_DIR/config.json"

mkdir -p "$CONFIG_DIR"

init_config() {
    if [ ! -f "$CONFIG_FILE" ]; then
        cat > "$CONFIG_FILE" <<EOF
{
  "gateway_ipv4": "192.168.30.153",
  "gateway_ipv6": "fe80::20c:29ff:fe2b:cd7d",
  "ssid": "",
  "auto_enable": true,
  "profiles": []
}
EOF
    fi
}

get_config() {
    local key="$1"
    init_config
    CONFIG_FILE="$CONFIG_FILE" CONFIG_KEY="$key" python3 <<'PY'
import json
import os

with open(os.environ["CONFIG_FILE"], "r", encoding="utf-8") as f:
    config = json.load(f)

value = config.get(os.environ["CONFIG_KEY"], "")
if isinstance(value, bool):
    print(str(value).lower())
elif isinstance(value, (list, dict)):
    print(json.dumps(value, ensure_ascii=False))
else:
    print(value)
PY
}

set_config() {
    local key="$1"
    local value="${2-}"
    init_config
    CONFIG_FILE="$CONFIG_FILE" CONFIG_KEY="$key" CONFIG_VALUE="$value" python3 <<'PY'
import json
import os

config_file = os.environ["CONFIG_FILE"]
key = os.environ["CONFIG_KEY"]
value = os.environ["CONFIG_VALUE"]

if key == "auto_enable":
    value = value.lower() == "true"

with open(config_file, "r", encoding="utf-8") as f:
    config = json.load(f)

config[key] = value

with open(config_file, "w", encoding="utf-8") as f:
    json.dump(config, f, indent=2, ensure_ascii=False)
PY
}

get_wifi_service() {
    local service
    service=$(networksetup -listallnetworkservices 2>/dev/null | grep -E '^(Wi-Fi|AirPort)$' | head -1)
    if [ -z "$service" ]; then
        service=$(networksetup -listnetworkserviceorder 2>/dev/null | awk -F'[(,)]' '/Wi-Fi|AirPort/ {print $2; exit}' | xargs)
    fi
    echo "$service"
}

get_wifi_interface() {
    networksetup -listallhardwareports 2>/dev/null | awk '/Wi-Fi|AirPort/{getline; print $2; exit}'
}

get_current_ssid() {
    local interface
    interface=$(get_wifi_interface)
    if [ -z "$interface" ]; then
        echo ""
        return
    fi

    local ssid=""
    # Method 1: ipconfig getsummary (fast and works on macOS Sonoma/Sequoia)
    if command -v ipconfig >/dev/null 2>&1; then
        ssid=$(ipconfig getsummary "$interface" 2>/dev/null | awk -F' : ' '/^[[:space:]]*SSID : / {print $2; exit}')
    fi

    # Method 2: airport command (older macOS)
    if [ -z "$ssid" ] && [ -x /System/Library/PrivateFrameworks/Apple80211.framework/Versions/Current/Resources/airport ]; then
        ssid=$(/System/Library/PrivateFrameworks/Apple80211.framework/Versions/Current/Resources/airport -I 2>/dev/null | awk -F': ' '/ SSID/ {print $2; exit}')
    fi

    # Method 3: networksetup command
    if [ -z "$ssid" ]; then
        ssid=$(networksetup -getairportnetwork "$interface" 2>/dev/null | sed 's/Current Wi-Fi Network: //')
    fi

    # Method 4: system_profiler fallback
    if [ -z "$ssid" ] || [[ "$ssid" == *"not associated"* ]]; then
        ssid=$(system_profiler SPAirPortDataType 2>/dev/null | awk -F': ' '/Current Network/ {getline; print $1; exit}' | sed 's/:$//' | xargs)
    fi

    if [[ "$ssid" == *"not associated"* ]] || [[ "$ssid" == *"off"* ]] || [[ "$ssid" == "<redacted>" ]]; then
        echo ""
    else
        echo "$ssid"
    fi
}

get_current_ip() {
    local service="$1"
    local device="$2"
    local ip
    ip=$(networksetup -getinfo "$service" 2>/dev/null | awk '/^IP address:/ {print $3}')
    if [ -z "$ip" ] || [ "$ip" = "none" ]; then
        ip=$(ifconfig "$device" 2>/dev/null | awk '/inet / {print $2; exit}')
    fi
    if [ "$ip" = "none" ]; then
        ip=""
    fi
    echo "$ip"
}

get_current_gateway() {
    local service="$1"
    local gw
    gw=$(networksetup -getinfo "$service" 2>/dev/null | awk '/^Router:/ {print $2}')
    if [ "$gw" = "none" ]; then
        gw=""
    fi
    echo "$gw"
}

get_current_dns() {
    local service="$1"
    networksetup -getdnsservers "$service" 2>/dev/null | grep -v "There aren't any DNS Servers" | tr '\n' ',' | sed 's/,$//'
}

is_gateway_active() {
    local target_gateway="${1:-$(get_config gateway_ipv4)}"
    local service
    service=$(get_wifi_service)

    if [ -z "$service" ] || [ -z "$target_gateway" ]; then
        echo "false"
        return
    fi

    local current_gateway
    local current_dns
    current_gateway=$(get_current_gateway "$service")
    current_dns=$(get_current_dns "$service")

    if [ "$current_gateway" = "$target_gateway" ] && [[ "$current_dns" == *"$target_gateway"* ]]; then
        echo "true"
    else
        echo "false"
    fi
}

print_status_json() {
    local service device ssid ip gw dns
    service=$(get_wifi_service)
    device=$(get_wifi_interface)
    ssid=$(get_current_ssid)
    ip=""
    gw=""
    dns=""
    if [ -n "$service" ]; then
        ip=$(get_current_ip "$service" "$device")
        gw=$(get_current_gateway "$service")
        dns=$(get_current_dns "$service")
    fi
    STATUS_SERVICE="$service" STATUS_DEVICE="$device" STATUS_SSID="$ssid" \
    STATUS_IP="$ip" STATUS_GW="$gw" STATUS_DNS="$dns" python3 <<'PY'
import json
import os

dns_raw = os.environ.get("STATUS_DNS", "").strip()
dns_list = [d.strip() for d in dns_raw.split(",") if d.strip()]
print(json.dumps({
    "service": os.environ.get("STATUS_SERVICE", ""),
    "device": os.environ.get("STATUS_DEVICE", ""),
    "ssid": os.environ.get("STATUS_SSID", ""),
    "ip": os.environ.get("STATUS_IP", ""),
    "gateway": os.environ.get("STATUS_GW", ""),
    "dns": dns_list,
}, ensure_ascii=False))
PY
}

enable_gateway() {
    local target_gateway="${1:-$(get_config gateway_ipv4)}"
    local target_gateway_ipv6="${2-}"
    if [ -z "$1" ]; then
        target_gateway_ipv6=$(get_config "gateway_ipv6")
    fi

    local service device
    service=$(get_wifi_service)
    device=$(get_wifi_interface)

    if [ -z "$service" ]; then
        echo "ERROR: 未找到 Wi-Fi 网络服务"
        exit 1
    fi

    if [ -z "$target_gateway" ]; then
        echo "ERROR: 未配置旁路由 IPv4 地址"
        exit 1
    fi

    local current_ip subnet_mask current_ipv6
    current_ip=$(networksetup -getinfo "$service" | awk '/^IP address:/ {print $3}')
    subnet_mask=$(networksetup -getinfo "$service" | awk '/^Subnet mask:/ {print $3}')
    current_ipv6=""

    if [ -n "$target_gateway_ipv6" ]; then
        current_ipv6=$(ifconfig "$device" 2>/dev/null | awk '/inet6 / && $2 !~ /^fe80:/ && $2 !~ /^fc/ && $2 !~ /^fd/ {print $2; exit}')
    fi

    if [ -z "$current_ip" ] || [ "$current_ip" = "none" ]; then
        current_ip=$(ifconfig "$device" 2>/dev/null | awk '/inet / {print $2; exit}')
        subnet_mask=$(ifconfig "$device" 2>/dev/null | awk '/inet / {print $4; exit}' | sed 's/0x//')
        if [ -n "$subnet_mask" ]; then
            subnet_mask=$(python3 -c "import socket,struct;print(socket.inet_ntoa(struct.pack('>I', int('$subnet_mask', 16))))")
        fi
    fi

    if [ -z "$current_ip" ] || [ "$current_ip" = "none" ]; then
        echo "ERROR: 当前网络尚未获取到 IPv4 地址"
        exit 1
    fi

    if [ -z "$subnet_mask" ] || [ "$subnet_mask" = "none" ]; then
        subnet_mask="255.255.255.0"
    fi

    echo "Setting IPv4: $current_ip/$subnet_mask, gateway: $target_gateway"
    networksetup -setmanual "$service" "$current_ip" "$subnet_mask" "$target_gateway"

    if [ -n "$target_gateway_ipv6" ]; then
        if [ -n "$current_ipv6" ]; then
            echo "Setting IPv6: $current_ipv6/64, gateway: $target_gateway_ipv6"
            networksetup -setv6manual "$service" "$current_ipv6" 64 "$target_gateway_ipv6"
        else
            echo "WARNING: No global IPv6 address found, skipping IPv6 route"
        fi
    fi

    echo "Setting DNS servers..."
    if [ -n "$target_gateway_ipv6" ]; then
        networksetup -setdnsservers "$service" "$target_gateway" "$target_gateway_ipv6"
    else
        networksetup -setdnsservers "$service" "$target_gateway"
    fi

    dscacheutil -flushcache 2>/dev/null || true
    killall -HUP mDNSResponder 2>/dev/null || true

    echo "Gateway enabled successfully"
}

restore_gateway() {
    local service
    service=$(get_wifi_service)

    if [ -z "$service" ]; then
        echo "ERROR: 未找到 Wi-Fi 网络服务"
        exit 1
    fi

    echo "Restoring to automatic configuration..."
    networksetup -setdhcp "$service"
    networksetup -setv6automatic "$service"
    networksetup -setdnsservers "$service" "Empty"

    dscacheutil -flushcache 2>/dev/null || true
    killall -HUP mDNSResponder 2>/dev/null || true

    echo "Gateway restored successfully"
}

switch_gateway() {
    local target_gateway="$1"
    local target_gateway_ipv6="${2-}"

    restore_gateway

    local service device ip
    service=$(get_wifi_service)
    device=$(get_wifi_interface)

    # Wait briefly for DHCP to assign the new network's IP address before applying manual gateway.
    for _ in 1 2 3 4 5 6 7 8 9 10 11 12; do
        sleep 0.5
        ip=$(get_current_ip "$service" "$device")
        if [ -n "$ip" ]; then
            break
        fi
    done

    enable_gateway "$target_gateway" "$target_gateway_ipv6"
}

test_latency() {
    python3 <<'PY'
import socket
import time

start = time.monotonic()
try:
    with socket.create_connection(("chatgpt.com", 443), timeout=6):
        elapsed_ms = int((time.monotonic() - start) * 1000)
        print(elapsed_ms)
except Exception:
    print(-1)
PY
}

case "$1" in
    init)
        init_config
        ;;
    get-config)
        get_config "$2"
        ;;
    set-config)
        set_config "$2" "$3"
        ;;
    get-ssid)
        get_current_ssid
        ;;
    status)
        print_status_json
        ;;
    is-active)
        is_gateway_active "$2"
        ;;
    enable)
        enable_gateway "$2" "$3"
        ;;
    switch)
        switch_gateway "$2" "$3"
        ;;
    restore)
        restore_gateway
        ;;
    test-latency)
        test_latency
        ;;
    *)
        echo "Usage: $0 {init|get-config|set-config|get-ssid|status|is-active|enable|switch|restore|test-latency}"
        exit 1
        ;;
esac
