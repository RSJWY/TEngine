#!/usr/bin/env bash
# 为运行 Unity 的当前 Linux 用户开放主板 SN 读取权限，并检查 CPU/MAC 读取条件。
# 默认安装；check 只检查、不提权；dry-run 只显示将执行的安装动作。

set -uo pipefail

RULE_NAME="99-rockey-device-id-read.rules"
RULES_DIR="/etc/udev/rules.d"
BOARD_SERIAL="/sys/class/dmi/id/board_serial"
CPU_INFO="/proc/cpuinfo"
ACTION="install"
TARGET_USER=""

info() { printf '[*] %s\n' "$*"; }
ok()   { printf '[✓] %s\n' "$*"; }
warn() { printf '[!] %s\n' "$*"; }
err()  { printf '[✗] %s\n' "$*" >&2; }

usage() {
    cat <<'EOF'
用法：
  ./install-device-id-read-rules.sh                 给当前用户安装规则并检查
  ./install-device-id-read-rules.sh check           只检查，不修改系统、不提权
  ./install-device-id-read-rules.sh dry-run         只显示规则，不修改系统、不提权
  ./install-device-id-read-rules.sh --user 用户名   指定运行 Unity 的用户

作用：
  1. 安装 /etc/udev/rules.d/99-rockey-device-id-read.rules。
  2. 将 board_serial 的属主设为目标用户、权限设为 0400，重启后仍生效。
  3. 立即修改当前 sysfs 权限，无需重新登录。
  4. 以目标用户身份实测主板 SN、/proc/cpuinfo 和物理网卡永久 MAC 是否可读。

说明：
  只放宽主板 SN；CPU 和网卡文件本来就可读，不修改它们的全局权限。
  永久 MAC 仅接受物理、非 USB 网卡且 addr_assign_type=0 的地址。
  当前用户被修改或随机化的 MAC 会被跳过，不会当成永久 MAC。
EOF
}

while [ "$#" -gt 0 ]; do
    case "$1" in
        install) ACTION="install" ;;
        check) ACTION="check" ;;
        dry-run|dryrun) ACTION="dry-run" ;;
        --user)
            [ "$#" -ge 2 ] || { err "--user 缺少用户名"; exit 1; }
            TARGET_USER="$2"
            shift
            ;;
        -h|--help|help) usage; exit 0 ;;
        *) err "未知参数：$1"; usage; exit 1 ;;
    esac
    shift
done

if [ -z "$TARGET_USER" ]; then
    if [ "$(id -u)" -eq 0 ] && [ -n "${SUDO_USER:-}" ] && [ "$SUDO_USER" != "root" ]; then
        TARGET_USER="$SUDO_USER"
    else
        TARGET_USER=$(id -un)
    fi
fi

case "$TARGET_USER" in
    ''|*[!A-Za-z0-9_.-]*)
        err "用户名含有不支持的字符：$TARGET_USER"
        exit 1
        ;;
esac

getent passwd "$TARGET_USER" >/dev/null 2>&1 || {
    err "用户不存在：$TARGET_USER"
    exit 1
}

print_rule() {
    printf 'ACTION=="add", SUBSYSTEM=="dmi", RUN+="/bin/chown %s %s", RUN+="/bin/chmod 0400 %s"\n' \
        "$TARGET_USER" "$BOARD_SERIAL" "$BOARD_SERIAL"
}

run_as_target() {
    if [ "$(id -un)" = "$TARGET_USER" ]; then
        "$@"
    elif command -v runuser >/dev/null 2>&1; then
        runuser -u "$TARGET_USER" -- "$@"
    elif command -v sudo >/dev/null 2>&1; then
        sudo -u "$TARGET_USER" -- "$@"
    else
        err "无法切换到目标用户执行检查：$TARGET_USER"
        return 1
    fi
}

check_prerequisites() {
    local failures=0 value normalized nic name address assign_type sys_path
    local cpu_data=""

    info "检查目标用户：$TARGET_USER"

    if [ ! -e "$BOARD_SERIAL" ]; then
        err "系统没有暴露 $BOARD_SERIAL，无法使用主板 SN"
        failures=$((failures + 1))
    elif value=$(run_as_target cat "$BOARD_SERIAL" 2>/dev/null); then
        normalized=$(printf '%s' "$value" | tr '[:upper:]' '[:lower:]' | tr -d '[:space:]')
        case "$normalized" in
            ''|none|default|defaultstring|unknown|notspecified|systemserialnumber|serialnumber|tobefilledbyo.e.m.|tobefilledbyoem)
                err "主板 SN 可读，但内容是无效占位符"
                failures=$((failures + 1))
                ;;
            *)
                if [[ "$normalized" =~ ^0+$ ]]; then
                    err "主板 SN 可读，但内容全为 0"
                    failures=$((failures + 1))
                else
                    ok "主板 SN 可由目标用户读取，且不是常见占位符"
                fi
                ;;
        esac
    else
        err "目标用户仍不能读取主板 SN"
        failures=$((failures + 1))
    fi

    if cpu_data=$(run_as_target cat "$CPU_INFO" 2>/dev/null); then
        ok "CPU 信息可由目标用户读取"
        local field
        for field in "model name" "cpu family" "model" "stepping"; do
            if printf '%s\n' "$cpu_data" | grep -q "^${field}[[:space:]]*:"; then
                ok "CPU 字段存在：$field"
            else
                err "CPU 字段缺失：$field（当前绑定方案按 x86 CPU 设计）"
                failures=$((failures + 1))
            fi
        done
    else
        err "目标用户不能读取 $CPU_INFO"
        failures=$((failures + 1))
    fi

    local mac_count=0
    for nic in /sys/class/net/*; do
        [ -e "$nic" ] || continue
        name=${nic##*/}
        [ "$name" = "lo" ] && continue
        [ -e "$nic/device" ] || continue

        sys_path=$(readlink -f "$nic" 2>/dev/null)
        case "$sys_path" in
            *"/usb"*)
                info "跳过 USB 网卡：$name"
                continue
                ;;
        esac

        if ! run_as_target test -r "$nic/address" || ! run_as_target test -r "$nic/addr_assign_type"; then
            err "目标用户不能读取网卡信息：$name"
            failures=$((failures + 1))
            continue
        fi

        address=$(run_as_target cat "$nic/address" 2>/dev/null)
        assign_type=$(run_as_target cat "$nic/addr_assign_type" 2>/dev/null)
        address=$(printf '%s' "$address" | tr '[:upper:]' '[:lower:]' | tr -d '[:space:]')
        assign_type=$(printf '%s' "$assign_type" | tr -d '[:space:]')

        if [ "$assign_type" != "0" ]; then
            warn "跳过非永久地址网卡：$name（addr_assign_type=$assign_type）"
            continue
        fi
        case "$address" in
            ''|00:00:00:00:00:00|*[!0-9a-f:]*)
                warn "跳过无效 MAC：$name"
                continue
                ;;
        esac

        mac_count=$((mac_count + 1))
        ok "永久物理 MAC 可由目标用户读取：$name"
    done

    if [ "$mac_count" -eq 0 ]; then
        err "没有筛选出可读的永久物理 MAC，不满足当前绑定方案"
        failures=$((failures + 1))
    else
        ok "共检测到 $mac_count 个可读的永久物理 MAC"
    fi

    if [ "$failures" -ne 0 ]; then
        err "检查未通过：$failures 项问题。Unity 会使用相同文件，因此当前不能确认绑定条件可用"
        return 1
    fi

    ok "检查通过：目标用户可读取主板 SN、CPU 字段和至少一个永久物理 MAC"
    return 0
}

if [ "$ACTION" = "check" ]; then
    check_prerequisites
    exit $?
fi

info "目标用户：$TARGET_USER"
info "目标规则：$RULES_DIR/$RULE_NAME"
print_rule

if [ "$ACTION" = "dry-run" ]; then
    info "演练模式：未修改系统"
    exit 0
fi

if [ "$(id -u)" -ne 0 ]; then
    command -v sudo >/dev/null 2>&1 || {
        err "安装需要 root；系统没有 sudo，请用 root 执行"
        exit 1
    }
    info "安装需要一次管理员权限，之后 Unity 无需 root"
    exec sudo -- "$0" --user "$TARGET_USER" install
fi

[ -d "$RULES_DIR" ] || { err "目录不存在：$RULES_DIR"; exit 1; }
[ -e "$BOARD_SERIAL" ] || { err "文件不存在：$BOARD_SERIAL"; exit 1; }

RULE_TARGET="$RULES_DIR/$RULE_NAME"
TMP_FILE=$(mktemp) || exit 1
print_rule > "$TMP_FILE"

if [ -f "$RULE_TARGET" ] && ! cmp -s "$TMP_FILE" "$RULE_TARGET"; then
    BACKUP="$RULE_TARGET.bak.$(date +%Y%m%d-%H%M%S)"
    cp -a "$RULE_TARGET" "$BACKUP" || { rm -f "$TMP_FILE"; err "备份旧规则失败"; exit 1; }
    ok "已备份旧规则：$BACKUP"
fi

if ! install -m 0644 -o root -g root "$TMP_FILE" "$RULE_TARGET"; then
    rm -f "$TMP_FILE"
    err "规则安装失败"
    exit 1
fi
rm -f "$TMP_FILE"
ok "规则已安装：$RULE_TARGET"

if command -v udevadm >/dev/null 2>&1; then
    udevadm control --reload-rules || { err "udev 规则重载失败"; exit 1; }
else
    warn "没有 udevadm；规则已安装，重启后生效"
fi

if ! chown "$TARGET_USER" "$BOARD_SERIAL" || ! chmod 0400 "$BOARD_SERIAL"; then
    err "无法立即修改主板 SN 权限，请检查系统是否允许修改 sysfs 属性"
    exit 1
fi
ok "当前主板 SN 权限已立即生效，无需重新登录"

check_prerequisites
