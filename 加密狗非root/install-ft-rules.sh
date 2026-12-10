#!/usr/bin/env bash
#==============================================================================
# install-ft-rules.sh  —— 交互式菜单版
#
# 飞天诚信 ROCKEY-ARM 加密狗 / 加密锁 —— 非 root 访问 udev 规则管理器
#
# 依据说明（同目录 ft.rules文件的部署.txt）：
#   1) 拷贝 ft.rules 到 /etc/udev/rules.d
#   2) 重新插拔加密锁
#
# 不带参数：弹出菜单（安装 / 体检 / 卸载 / 深度清理 / 恢复备份 / 看内容 / 帮助）
# 带参数 ：直接执行，适合脚本化
#
# 提权：普通用户直接跑即可 —— 脚本一启动就弹 sudo 密码提示，拿到 root 后再进菜单，
#       之后全程不再询问。已经用 sudo 跑、或本身就是 root 时不会重复提示。
#       唯独 check / dry-run / help 三个只读模式不提权。
#
#   ./install-ft-rules.sh                      交互式菜单（自动按需提权）
#   ./install-ft-rules.sh install              直接安装
#   ./install-ft-rules.sh check                只体检
#   ./install-ft-rules.sh uninstall            卸载（保留备份）
#   ./install-ft-rules.sh clean                深度清理（连备份一起删）
#   ./install-ft-rules.sh dry-run              演练
#   ./install-ft-rules.sh help                 帮助
#
# 麒麟/统信上若报「KYSEC: 权限不够」无法直接执行脚本，改用：
#   bash -s -- < /路径/install-ft-rules.sh
# （这种方式下脚本同样会自动提权，不要在 sudo 外层再套一层）
#==============================================================================

set -uo pipefail

#------------------------------ 可调参数 --------------------------------------
VENDOR="096e"                        # 飞天诚信 USB 厂商号
PRODUCTS=("0209" "020A")             # 支持的型号（ROCKEY-ARM 系列）
RULE_NAME="99-ft.rules"              # 装进 rules.d 的文件名（数字前缀别去掉）
RULES_DIR="/etc/udev/rules.d"
SYMLINK_PATH="/dev/usb_rockeyarm"    # 规则里声明的软链接
FILE_MODE="0644"
BACKTITLE="加密狗规则管理"
#------------------------------------------------------------------------------

MODE=""             # 空 = 交互菜单
SRC_FILE=""
EXPLICIT_NAME=""
TARGET_DIR_OVERRIDE=""
HAVE_TTY=0
UI=""               # whiptail | plain

#============================== 终端 / 交互底层 ===============================
open_tty() {
    # 脚本可能是以 `bash -s -- < 脚本` 方式跑的，那时 stdin 是脚本正文，
    # 交互输入必须走 /dev/tty，否则会读到脚本自己的下一行。
    # 注意：错误重定向要包住整个 exec，否则打不开 /dev/tty 时会漏出报错。
    if { exec 3<>/dev/tty; } 2>/dev/null; then HAVE_TTY=1; else HAVE_TTY=0; fi
}

setup_ui() {
    if [ "$HAVE_TTY" -eq 1 ] && command -v whiptail >/dev/null 2>&1 \
       && [ -n "${TERM:-}" ] && [ "${TERM:-dumb}" != "dumb" ] && [ -t 1 ]; then
        UI="whiptail"
    else
        UI="plain"
    fi
}

if [ -t 1 ]; then
    C_R=$'\033[31m'; C_G=$'\033[32m'; C_Y=$'\033[33m'; C_B=$'\033[36m'
    C_W=$'\033[1m';  C_D=$'\033[2m';  C_0=$'\033[0m'
else
    C_R=''; C_G=''; C_Y=''; C_B=''; C_W=''; C_D=''; C_0=''
fi
info() { printf '%s[*]%s %s\n' "$C_B" "$C_0" "$*"; }
ok()   { printf '%s[✓]%s %s\n' "$C_G" "$C_0" "$*"; }
warn() { printf '%s[!]%s %s\n' "$C_Y" "$C_0" "$*"; }
err()  { printf '%s[✗]%s %s\n' "$C_R" "$C_0" "$*" >&2; }
hr()   { printf '%s%s%s\n' "$C_D" "----------------------------------------------------------" "$C_0"; }

read_line_tty() {   # read_line_tty 变量名
    local __v="$1"
    if [ "$HAVE_TTY" -eq 1 ]; then read -r -u 3 "$__v"; else read -r "$__v"; fi
}

pause_plain() {
    if [ "$HAVE_TTY" -eq 1 ]; then
        printf '\n%s按回车返回菜单…%s' "$C_D" "$C_0"; read -r -u 3 _
    else
        printf '\n'
    fi
}

# ---- 统一对话框接口：有 whiptail 就用，否则退化为纯文本 ----
ui_msg() {   # 标题 正文
    if [ "$UI" = "whiptail" ]; then
        whiptail --title "$1" --backtitle "$BACKTITLE" --msgbox "$2" 20 74 3>&1 1>&2 2>&3 < /dev/tty
        case $? in 0) return 0 ;; *) UI="plain"; warn "whiptail 启动失败，已切换为纯文本界面" ;; esac
    fi
    hr; printf '%s%s%s\n' "$C_W" "$1" "$C_0"; hr; printf '%b\n' "$2"; hr; pause_plain
}

ui_yesno() {    # 标题 正文 → 0=是 1=否（默认否）
    if [ "$UI" = "whiptail" ]; then
        whiptail --title "$1" --backtitle "$BACKTITLE" --defaultno --yesno "$2" 20 74 3>&1 1>&2 2>&3 < /dev/tty
        local rc=$?
        case $rc in
            0) return 0 ;;
            1) return 1 ;;
            *) UI="plain"; warn "whiptail 启动失败，已切换为纯文本界面" ;;
        esac
    fi
    printf '%b\n' "$2"
    printf '\n%s[y/N]%s ' "$C_Y" "$C_0"
    read_line_tty REPLY || return 1
    case "$REPLY" in y|Y|yes|YES|是) return 0 ;; *) return 1 ;; esac
}

ui_menu() {     # 提示 tag1 描述1 tag2 描述2 …
    local prompt="$1"; shift
    if [ "$UI" = "whiptail" ]; then
        whiptail --title "加密狗规则管理" --backtitle "$BACKTITLE" \
                 --menu "$prompt" 22 78 12 "$@" 3>&1 1>&2 2>&3 < /dev/tty
        return $?
    fi
    printf '\n%s%s%s\n' "$C_W" "$prompt" "$C_0"
    while [ $# -ge 2 ]; do
        printf '  %s%-3s%s %s\n' "$C_B" "$1" "$C_0" "$2"
        shift 2
    done
    printf '  选择> '
    read_line_tty REPLY
}

#============================== 数据采集 ======================================
find_src() {
    if [ -n "$SRC_FILE" ]; then
        [ -f "$SRC_FILE" ] && { printf '%s\n' "$SRC_FILE"; return 0; }
        return 1
    fi
    local self_dir="" cand
    case "$0" in
        */*) self_dir=$(cd "$(dirname "$0")" 2>/dev/null && pwd) ;;
    esac
    local cands=(
        "${FT_RULES_FILE:-}"
        "$self_dir/ft.rules"
        "$PWD/ft.rules"
        "/media/jrcy/Ventoy/加密狗非root/ft.rules"
        "$RULES_DIR/$RULE_NAME"
    )
    for cand in "${cands[@]}"; do
        [ -n "$cand" ] && [ -f "$cand" ] && { printf '%s\n' "$cand"; return 0; }
    done
    cand=$(find /media /run/media /mnt -maxdepth 4 -name 'ft.rules' -type f 2>/dev/null | head -n1)
    [ -n "$cand" ] && { printf '%s\n' "$cand"; return 0; }
    return 1
}

dongle_devices() {  # 每行：设备节点  sysfs路径  PID
    local d v p bus dev hit want
    for d in /sys/bus/usb/devices/*; do
        case "${d##*/}" in *:*) continue ;; esac
        [ -r "$d/idVendor" ] || continue
        v=$(<"$d/idVendor") || continue
        [ "$v" = "$VENDOR" ] || continue
        p=$(<"$d/idProduct") || continue
        hit=""
        for want in "${PRODUCTS[@]}"; do
            [ "$p" = "$want" ] && { hit=1; break; }
        done
        [ -n "$hit" ] || continue
        bus=$(<"$d/busnum"); dev=$(<"$d/devnum")
        printf '%s %s %s\n' "$(printf '/dev/bus/usb/%03d/%03d' "$((10#$bus))" "$((10#$dev))")" "$d" "$p"
    done
}

list_backups() { ls -1t "$RULES_DIR/$RULE_NAME".bak.* "$RULES_DIR/ft.rules.bak."* 2>/dev/null; }

rule_installed() { [ -f "$RULES_DIR/$RULE_NAME" ] || [ -f "$RULES_DIR/ft.rules" ]; }

status_line() {
    local r d x=""
    if rule_installed; then r="规则 已安装"; else r="规则 未安装"; fi
    if [ -n "$(dongle_devices)" ]; then d="加密锁 在线"; else d="加密锁 未插"; fi
    if [ "$(id -u)" -ne 0 ]; then
        if [ -n "$SUDO" ]; then x=" · 已提权"; else x=" · 未提权"; fi
    fi
    printf '%s · %s%s' "$r" "$d" "$x"
}

#============================== 自动提权 ======================================
# 策略：启动时就向用户索要 sudo 密码（输入一次），拿到 root 后再进菜单；
#       之后所有需要权限的操作都走 sudo，全程不再重复询问。
SUDO=""             # 提权成功后置为 "sudo"
ELEV=""             # root | ask | none

init_elevation() {
    if [ "$(id -u)" -eq 0 ]; then
        ELEV="root"
    elif command -v sudo >/dev/null 2>&1; then
        ELEV="ask"
    else
        ELEV="none"
    fi
}

# 执行需要 root 的命令；已经是 root 就直接跑，否则套 sudo
run_root() {
    if [ "$(id -u)" -eq 0 ]; then "$@"; return $?; fi
    if [ -n "$SUDO" ]; then sudo "$@"; return $?; fi
    return 1
}

# 启动时提权：非 root 就立刻弹密码提示，拿不到权限直接退出
startup_elevate() {
    [ "$(id -u)" -eq 0 ] && { ELEV="root"; return 0; }
    [ -n "$SUDO" ] && return 0

    case "$ELEV" in
        ask)
            printf '%s[*]%s 需要管理员权限，请输入当前用户的 sudo 密码…\n' "$C_B" "$C_0"
            # 有 tty 时从 tty 读密码：避免 `bash -s < 脚本` 时把脚本正文当密码读掉
            if [ "$HAVE_TTY" -eq 1 ]; then sudo -v < /dev/tty; else sudo -v < /dev/null; fi
            if [ $? -eq 0 ]; then
                SUDO="sudo"
                ok "已获得 root 权限（本次运行内不再询问）"
                return 0
            fi
            err "未获得 root 权限，已退出。可改用 su - 切到 root 后再运行。"
            return 1
            ;;
        none)
            err "系统里没有 sudo，请用 su - 切到 root 后再运行本脚本。"
            return 1
            ;;
        *)
            return 1
            ;;
    esac
}

# 兜底：会话中 sudo 凭据过期时补一次（正常情况下启动时已经拿到）
ensure_root() {
    [ "$(id -u)" -eq 0 ] && return 0
    if [ -n "$SUDO" ]; then
        sudo -n -v >/dev/null 2>&1 && return 0
        SUDO=""
    fi
    startup_elevate
}

#============================== 安装 ==========================================
reload_rules() {
    command -v udevadm >/dev/null 2>&1 || { warn "系统没有 udevadm，跳过重载"; return 0; }
    local out
    info "重载 udev 规则 …"
    if ! out=$(run_root udevadm control --reload-rules 2>&1); then
        [ -n "$out" ] && printf '      %s\n' "$out"
        warn "重载失败 —— 多半是没拿到 root 权限"
    fi
    info "触发 usb 子系统重新匹配 …"
    run_root udevadm trigger --action=change --subsystem-match=usb >/dev/null 2>&1 || true
    sleep 0.5
}

hotfix_live_devices() {
    local lines; lines=$(dongle_devices)
    if [ -z "$lines" ]; then
        info "当前没插加密锁，跳过在线修正（插上时规则会自动生效）"
        return 0
    fi
    local node syspath pid
    while read -r node syspath pid; do
        if run_root chmod 0777 "$node" 2>/dev/null; then ok "已放开权限：$node"; else warn "改权限失败：$node"; fi
        run_root ln -sfn "$node" "$SYMLINK_PATH" && ok "已建立软链接：$SYMLINK_PATH -> $node"
    done <<< "$lines"
}

action_install() {
    local dry="${1:-0}"
    local src target="$RULES_DIR/$RULE_NAME"

    src=$(find_src) || { err "找不到 ft.rules。用 -f 指定路径，或把 ft.rules 放到脚本同目录。"; return 1; }
    info "规则源文件：$src"

    if ! grep -q "idVendor}==\"$VENDOR\"" "$src" 2>/dev/null; then
        err "$src 里没有 idVendor $VENDOR，不像是加密狗规则，已中止。"
        return 1
    fi

    if [ "$dry" = "1" ]; then
        hr; info "演练模式：以下动作不会真的执行"; hr
        info "install -m $FILE_MODE -o root -g root '$src' '$target'"
        info "udevadm control --reload-rules && udevadm trigger --subsystem-match=usb"
        info "chmod 0777 <已插入的加密锁节点> + 补软链接 $SYMLINK_PATH"
        hr; ok "演练结束，去掉 dry-run 即真正部署"
        return 0
    fi

    ensure_root || return 1
    [ -d "$RULES_DIR" ] || run_root mkdir -p "$RULES_DIR"

    if [ -f "$target" ]; then
        if cmp -s "$src" "$target"; then
            info "$target 内容已与源文件一致，无需覆盖"
        else
            local bak="$target.bak.$(date +%Y%m%d-%H%M%S)"
            run_root cp -a "$target" "$bak" && ok "已备份旧规则：$bak"
        fi
    fi

    if run_root install -m "$FILE_MODE" -o root -g root "$src" "$target"; then
        ok "已安装规则：$target"
    else
        warn "拷贝失败，常见原因："
        warn "  1) sudo 提权被取消 → 重新运行本脚本并输入密码"
        warn "  2) 麒麟 KYSEC 文件保护拦截 → sudo getstatus 查看，必要时 sudo setstatus softmode"
        return 1
    fi

    reload_rules
    hotfix_live_devices
    hr; action_check
    return 0
}

#============================== 体检 ==========================================
action_check() {
    local target="$RULES_DIR/$RULE_NAME"
    info "加密狗 udev 规则体检"

    if [ -f "$target" ]; then
        ok "规则已安装：$target  ($(stat -c '%A %U:%G %s字节' "$target" 2>/dev/null))"
        if grep -q "idVendor}==\"$VENDOR\"" "$target" 2>/dev/null; then
            ok "内容包含厂商号 $VENDOR"
        else
            warn "内容里没有 $VENDOR，可能不是这份规则"
        fi
    else
        warn "规则未安装：$target 不存在"
        [ -f "$RULES_DIR/ft.rules" ] && warn "发现 $RULES_DIR/ft.rules（无数字前缀，有被系统规则覆盖的风险）"
    fi

    local conflicts
    conflicts=$(grep -rl "idVendor}==\"$VENDOR\"" /usr/lib/udev/rules.d /lib/udev/rules.d "$RULES_DIR" 2>/dev/null | grep -v "$target\$" || true)
    if [ -n "$conflicts" ]; then
        warn "另有规则也匹配 $VENDOR，注意执行顺序："
        printf '      %s\n' $conflicts
    fi

    local lines; lines=$(dongle_devices)
    if [ -z "$lines" ]; then
        warn "未检测到加密锁（VID $VENDOR，PID ${PRODUCTS[*]}）—— 插上后再试一次"
    else
        local node syspath pid
        while read -r node syspath pid; do
            ok "检测到加密锁：$node  (PID $pid)"
            printf '      %s\n' "$(stat -c '权限 %A  属主 %U:%G' "$node" 2>/dev/null || echo '节点不可读')"
        done <<< "$lines"
    fi

    if [ -L "$SYMLINK_PATH" ]; then
        ok "软链接 $SYMLINK_PATH -> $(readlink "$SYMLINK_PATH")"
    else
        warn "软链接 $SYMLINK_PATH 不存在（插拔一次加密锁，或重跑安装即可创建）"
    fi

    local bks; bks=$(list_backups)
    if [ -n "$bks" ]; then
        info "备份文件（$(printf '%s\n' "$bks" | wc -l) 个）："
        printf '      %s\n' $bks
    fi

    hr
    echo "非 root 用户要能读写上面那个 /dev/bus/usb/... 节点（权限 666/777），"
    echo "并且 $SYMLINK_PATH 可访问，加密狗程序才能不提权直接用。"
    hr
    return 0
}

#============================== 卸载 / 清理 ====================================
action_uninstall() {   # 1 = 保留备份；0 = 连备份一起删（深度清理）
    local keep_bak="$1" n=0 f
    ensure_root || return 1

    for f in "$RULES_DIR/$RULE_NAME" "$RULES_DIR/ft.rules"; do
        if [ -f "$f" ]; then run_root rm -f "$f" && { ok "已删除规则：$f"; n=1; }; fi
    done

    if [ -L "$SYMLINK_PATH" ]; then
        run_root rm -f "$SYMLINK_PATH" && { ok "已删除软链接：$SYMLINK_PATH"; n=1; }
    fi

    if [ "$keep_bak" != "1" ]; then
        local bks; bks=$(list_backups)
        if [ -n "$bks" ]; then
            while IFS= read -r f; do
                run_root rm -f "$f" && ok "已删除备份：$f"
            done <<< "$bks"
            n=1
        fi
    fi

    [ "$n" -eq 0 ] && info "没有找到需要删除的规则或软链接"
    reload_rules
    if [ "$keep_bak" = "1" ]; then
        ok "卸载完成。备份保留，可随时在菜单里「从备份恢复」。"
    else
        ok "深度清理完成：规则、软链接、备份文件都已删除。"
    fi
    return 0
}

#============================== 恢复备份 ======================================
action_restore() {
    local bks; bks=$(list_backups)
    if [ -z "$bks" ]; then
        warn "没有可用的备份（$RULES_DIR/$RULE_NAME.bak.*）"
        return 1
    fi
    local items=() i=1 f
    while IFS= read -r f; do
        items+=("$i" "$(basename "$f")")
        i=$((i+1))
    done <<< "$bks"

    local pick=""
    if [ "$UI" = "whiptail" ]; then
        pick=$(ui_menu "选择要恢复的备份：" "${items[@]}") || { warn "已取消"; return 1; }
    else
        ui_menu "选择要恢复的备份：" "${items[@]}" || { warn "已取消"; return 1; }
        pick="$REPLY"
    fi

    case "$pick" in
        ''|*[!0-9]*) warn "选择无效，已取消"; return 1 ;;
    esac
    local chosen; chosen=$(printf '%s\n' "$bks" | sed -n "${pick}p")
    [ -n "$chosen" ] && [ -f "$chosen" ] || { warn "选择无效"; return 1; }

    ensure_root || return 1
    if run_root install -m "$FILE_MODE" -o root -g root "$chosen" "$RULES_DIR/$RULE_NAME"; then
        ok "已从备份恢复：$(basename "$chosen") → $RULES_DIR/$RULE_NAME"
        reload_rules
    fi
    return 0
}

#============================== 看内容 / 帮助 =================================
action_show_rule() {
    local f="$RULES_DIR/$RULE_NAME"
    [ -f "$f" ] || f="$RULES_DIR/ft.rules"
    if [ ! -f "$f" ]; then
        f=$(find_src) || { warn "本机没装规则，也找不到源文件 ft.rules"; return 1; }
        warn "规则尚未安装，下面显示的是源文件：$f"
    else
        info "规则文件：$f"
    fi
    hr; cat "$f" 2>/dev/null; hr
    return 0
}

action_help() {
    cat <<EOF
这份规则干什么
  USB 加密锁默认只有 root 能用，普通用户跑加密狗程序会报「找不到锁 / 权限不足」。
  ft.rules 把 VID $VENDOR（PID ${PRODUCTS[*]}）的设备节点权限放开到 0777，
  并建一个固定软链接 $SYMLINK_PATH，装好后普通用户直接就能用。

装到哪
  $RULES_DIR/$RULE_NAME     （加 99- 前缀，避免被系统自带规则覆盖）

菜单各项的区别
  安装 / 更新   拷规则 + reload + trigger；已插入的锁立刻可读，不需要真的拔插
  查看状态      规则是否就位、设备是否在线、节点权限、软链接、备份列表
  卸载规则      删规则和软链接，.bak 备份保留，随时可恢复
  深度清理      连 .bak 一起删，回到没装过的状态
  从备份恢复    把某次安装前的旧规则还原回去

权限 / 提权
  写 $RULES_DIR 需要 root，本脚本启动时就会处理：
    · 普通用户直接 ./install-ft-rules.sh 跑 → 一开始就提示输入 sudo 密码
    · 密码只需输一次，拿到权限后才进菜单，后面所有操作都不再问
    · 已经用 sudo 跑、或本身就是 root → 不会重复提示
    · 只有 check / dry-run / help 是只读的，不提权

KYSEC 报权限不够、脚本跑不起来时
  bash -s -- < /路径/install-ft-rules.sh
  （此时不要把 sudo 套在最外层，脚本自己会提权）
EOF
    return 0
}

#============================== 菜单 =========================================
run_action() {   # 标题 命令…
    local title="$1"; shift
    case "$UI" in whiptail) clear ;; esac
    hr; printf '%s%s%s\n' "$C_W" "$title" "$C_0"; hr
    "$@"
    local rc=$?
    pause_plain
    case "$UI" in whiptail) clear ;; esac
    return $rc
}

main_menu() {
    while :; do
        BACKTITLE="加密狗规则管理   $(status_line)"
        local items=(
            1 "安装 / 更新规则   — 拷贝 ft.rules 并立即生效"
            2 "查看当前状态     — 规则、设备、权限、软链接体检"
            3 "卸载规则         — 删除规则与软链接，保留备份"
            4 "深度清理         — 删除规则 + 软链接 + 全部备份"
        )
        [ -n "$(list_backups)" ] && items+=(5 "从备份恢复       — 把 .bak 还原成 $RULE_NAME")
        items+=(
            6 "查看规则内容     — 看系统里那一份规则长什么样"
            7 "帮助说明"
            0 "退出"
        )

        local choice=""
        if [ "$UI" = "whiptail" ]; then
            choice=$(ui_menu "当前状态：$(status_line)\n\n请选择操作：" "${items[@]}")
            local mrc=$?
            if [ "$mrc" -gt 1 ]; then
                UI="plain"; warn "whiptail 启动失败，已切换为纯文本界面"; continue
            fi
            [ "$mrc" -ne 0 ] && break
        else
            printf '\n%s══ 加密狗规则管理 ══%s  %s%s%s\n' "$C_W" "$C_0" "$C_D" "$(status_line)" "$C_0"
            ui_menu "请选择操作：" "${items[@]}" || break
            choice="$REPLY"
        fi

        case "$choice" in
            1) run_action "安装 / 更新规则" action_install 0 ;;
            2) run_action "状态体检"        action_check ;;
            3)
                if ui_yesno "卸载规则" "将删除：\n  $RULES_DIR/$RULE_NAME\n  $SYMLINK_PATH（软链接）\n\n.bak 备份会保留，可随时恢复。\n\n确定卸载？"; then
                    run_action "卸载规则" action_uninstall 1
                fi
                ;;
            4)
                local bks n; bks=$(list_backups); n=0
                [ -n "$bks" ] && n=$(printf '%s\n' "$bks" | wc -l)
                if ui_yesno "深度清理" "将删除：\n  $RULES_DIR/$RULE_NAME\n  $SYMLINK_PATH（软链接）\n  以及 $n 个 .bak 备份文件\n\n备份一并删除，之后无法恢复。\n\n确定深度清理？"; then
                    run_action "深度清理" action_uninstall 0
                fi
                ;;
            5) run_action "从备份恢复" action_restore ;;
            6) run_action "规则内容"   action_show_rule ;;
            7) run_action "帮助说明"   action_help ;;
            0|q|Q|'') break ;;
            *) : ;;
        esac
    done
    clear 2>/dev/null || true
    printf '%s已退出。%s\n' "$C_D" "$C_0"
}

#============================== 入口 =========================================
usage() {
    cat <<'EOF'
install-ft-rules.sh —— 飞天 ROCKEY-ARM 加密狗非 root 访问 udev 规则管理器

不带参数 = 交互式菜单（推荐）：
  ./install-ft-rules.sh               菜单里选：安装 / 体检 / 卸载 / 深度清理 / 恢复备份

带参数 = 直接执行（适合脚本化）：
  ./install-ft-rules.sh install           安装或更新规则
  ./install-ft-rules.sh check             只体检
  ./install-ft-rules.sh uninstall         卸载（保留备份）
  ./install-ft-rules.sh clean             深度清理（含备份）
  ./install-ft-rules.sh dry-run           演练，不动系统
  ./install-ft-rules.sh restore           交互选择备份并恢复
  ./install-ft-rules.sh help              本帮助

提权：
  直接以普通用户运行即可。脚本启动时就会提示输入 sudo 密码（一次），拿到权限后
  才进菜单，后续操作全程不再询问。用 sudo 直接跑、或本身是 root 则不会提示。
  只读的 check / dry-run / help 不需要权限，因此不会弹密码。

可选修饰：
  -f, --file <路径>        指定 ft.rules 源文件
      --name <文件名>      指定装进 rules.d 的文件名（默认 99-ft.rules）
  -t, --target-dir <目录>  指定规则安装目录（默认 /etc/udev/rules.d，测试用）

麒麟/统信若报「KYSEC: 权限不够」，改用（不要再套 sudo，脚本自己提权）：
  bash -s -- < /路径/install-ft-rules.sh
EOF
}

main() {
    while [ $# -gt 0 ]; do
        case "$1" in
            -h|--help|help)                    MODE="help" ;;
            install|check|uninstall|clean|restore) MODE="$1" ;;
            dry-run|dryrun)                    MODE="dry-run" ;;
            -f|--file)       SRC_FILE="${2:-}"; shift ;;
            --name)          EXPLICIT_NAME="${2:-}"; shift ;;
            -t|--target-dir) TARGET_DIR_OVERRIDE="${2:-}"; shift ;;
            *) err "未知参数：$1"; usage; exit 1 ;;
        esac
        shift
    done
    [ -n "$EXPLICIT_NAME" ] && RULE_NAME="$EXPLICIT_NAME"
    [ -n "$TARGET_DIR_OVERRIDE" ] && RULES_DIR="$TARGET_DIR_OVERRIDE"

    open_tty
    setup_ui
    init_elevation

    if [ -z "$MODE" ] && [ "$HAVE_TTY" -eq 0 ]; then
        err "当前没有可交互的终端，无法打开菜单。"
        echo "可用命令行模式，例如：$0 install"
        exit 1
    fi

    # 只读模式（体检 / 演练 / 帮助）不提权；其余一律启动即提权
    case "$MODE" in
        ""|install|uninstall|clean|restore)
            startup_elevate || exit 1
            ;;
    esac

    if [ -z "$MODE" ]; then
        main_menu
        exit 0
    fi

    case "$MODE" in
        install)   action_install 0 ;;
        dry-run)   action_install 1 ;;
        check)     action_check ;;
        uninstall) action_uninstall 1 ;;
        clean)     action_uninstall 0 ;;
        restore)   action_restore ;;
        help)      usage ;;
    esac
}

main "$@"
