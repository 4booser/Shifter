#!/usr/bin/env bash
# Prepares a fresh VPS to run Shifter. Handles Arch and Debian/Ubuntu, because
# those are what people actually get handed by a provider.
#
# Idempotent: running it twice changes nothing the second time, which matters
# because the first run is the one most likely to be interrupted.
set -euo pipefail

DEPLOY_USER="${DEPLOY_USER:-deploy}"
APP_DIR=/opt/shifter

if [ "$(id -u)" -ne 0 ]; then
    echo "нужен root" >&2
    exit 1
fi

# ==== A key to come back in with ====

# Asked before anything is changed: this script ends by switching password
# logins off, so a key has to be in place first. Without one it stops here
# and says what to do. ssh-keygen is the judge of what a key is.
ROOT_KEYS=${ROOT_KEYS:-/root/.ssh/authorized_keys}

if [ ! -s "$ROOT_KEYS" ] || ! ssh-keygen -l -f "$ROOT_KEYS" >/dev/null 2>&1; then
    echo "нет ключей в $ROOT_KEYS" >&2
    echo "положите туда свой публичный ключ (ssh-copy-id root@сервер) и запустите bootstrap ещё раз" >&2
    exit 1
fi

# ==== Which distribution ====

# shellcheck source=/dev/null
. /etc/os-release
FAMILY=""

case "${ID}${ID_LIKE:-}" in
    *arch*) FAMILY=arch ;;
    *debian*|*ubuntu*) FAMILY=debian ;;
    *) echo "неизвестный дистрибутив: $ID" >&2; exit 1 ;;
esac

echo "==> $PRETTY_NAME ($FAMILY)"

# ==== Packages ====

if [ "$FAMILY" = arch ]; then
    # Never -Sy on its own: Arch is a rolling release and a partial upgrade
    # leaves a system that installs packages against libraries it does not
    # have. -Syu is the only safe form.
    #
    # cronie, because Arch installs no cron and everything the box does for
    # itself — the nightly dump, the restore drills, the watch — is a line in
    # the deploy user's crontab. bzip2 unpacks the restic that carries the
    # dumps off the machine (docker/offsite.sh).
    pacman -Syu --noconfirm --needed \
        git curl ufw fail2ban docker docker-compose docker-buildx cronie bzip2
    CRON=cronie
else
    export DEBIAN_FRONTEND=noninteractive
    apt-get update -qq
    # python3-systemd is what lets fail2ban read the journal, which is where
    # sshd logs here.
    apt-get install -y -qq ca-certificates curl git ufw fail2ban cron bzip2 python3-systemd
    CRON=cron

    if ! command -v docker >/dev/null; then
        # Docker keeps separate repositories for Debian and Ubuntu, and the
        # wrong one fails apt-get update outright: Debian's codenames do not
        # exist under linux/ubuntu. Derivatives say which they follow in
        # ID_LIKE, and an Ubuntu derivative names its base in UBUNTU_CODENAME.
        if [ "$ID" = ubuntu ] || [[ " ${ID_LIKE:-} " == *" ubuntu "* ]]; then
            DOCKER_OS=ubuntu
            DOCKER_CODENAME=${UBUNTU_CODENAME:-$VERSION_CODENAME}
        else
            DOCKER_OS=debian
            DOCKER_CODENAME=$VERSION_CODENAME
        fi

        install -m 0755 -d /etc/apt/keyrings
        curl -fsSL "https://download.docker.com/linux/$DOCKER_OS/gpg" \
            -o /etc/apt/keyrings/docker.asc
        chmod a+r /etc/apt/keyrings/docker.asc

        echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] \
https://download.docker.com/linux/$DOCKER_OS $DOCKER_CODENAME stable" \
            > /etc/apt/sources.list.d/docker.list

        apt-get update -qq
        apt-get install -y -qq docker-ce docker-ce-cli containerd.io \
            docker-buildx-plugin docker-compose-plugin
    fi
fi

systemctl enable --now docker
systemctl enable --now "$CRON"

# Arch ships compose as a standalone binary in some versions; the CLI only
# finds it as "docker compose" when it sits in a plugin directory.
if ! docker compose version >/dev/null 2>&1; then
    if [ -x /usr/bin/docker-compose ]; then
        install -d /usr/local/lib/docker/cli-plugins
        ln -sf /usr/bin/docker-compose \
            /usr/local/lib/docker/cli-plugins/docker-compose
    fi
fi

# ==== Deploy user ====

# Deployments do not need root. This user can drive docker and nothing else.
if ! id -u "$DEPLOY_USER" >/dev/null 2>&1; then
    useradd --create-home --shell /bin/bash "$DEPLOY_USER"
    passwd --lock "$DEPLOY_USER"
fi

usermod -aG docker "$DEPLOY_USER"

install -d -m 0700 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "/home/$DEPLOY_USER/.ssh"

install -d -m 0755 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "$APP_DIR"
install -d -m 0755 -o "$DEPLOY_USER" -g "$DEPLOY_USER" "$APP_DIR/docker"

# ==== Keys for the deploy user ====

# The keys that reach root reach the deploy user too. Added to what is there,
# never written over it: a second run used to replace the file with root's,
# and every key given to the deploy user since — the one a check of the
# server signs in with, say — was gone without a word.
DEPLOY_KEYS=${DEPLOY_KEYS:-/home/$DEPLOY_USER/.ssh/authorized_keys}

if [ ! -e "$DEPLOY_KEYS" ]; then
    : > "$DEPLOY_KEYS"
fi

# A last line without its newline would run into the first key added.
if [ -s "$DEPLOY_KEYS" ] && [ -n "$(tail -c 1 "$DEPLOY_KEYS")" ]; then
    echo >> "$DEPLOY_KEYS"
fi

added=0

while IFS= read -r key || [ -n "$key" ]; do
    # A file saved on Windows ends its lines in CR, which is not the key.
    key=${key%$'\r'}

    case $key in
        '' | '#'*) continue ;;
    esac

    if ! grep -qxF -- "$key" "$DEPLOY_KEYS"; then
        printf '%s\n' "$key" >> "$DEPLOY_KEYS"
        added=$((added + 1))
    fi
done < "$ROOT_KEYS"

chmod 0600 "$DEPLOY_KEYS"
chown "$DEPLOY_USER:$DEPLOY_USER" "$DEPLOY_KEYS"
echo "ключи $DEPLOY_USER: добавлено $added, всего $(grep -c -v -e '^#' -e '^[[:space:]]*$' "$DEPLOY_KEYS")"

# ==== Firewall ====

ufw allow 22/tcp
ufw allow 80/tcp
ufw allow 443/tcp
# Postgres is not published by the production stack, so no rule for it exists —
# deliberately absent rather than forgotten.
ufw --force enable
systemctl enable ufw

# ==== SSH ====

# Keys only, and checked by asking sshd.
#
# The three lines go into a file of their own, named to sort first in the
# drop-in directory, and the directory is included first in the main file:
# sshd uses the first value it reads for each keyword.
SSHD_CONFIG=${SSHD_CONFIG:-/etc/ssh/sshd_config}
SSHD_DROPIN_DIR=${SSHD_DROPIN_DIR:-/etc/ssh/sshd_config.d}
SSHD_OURS=$SSHD_DROPIN_DIR/00-shifter.conf

# What was there, both files, to put back if sshd will not take what is
# written below: a configuration it cannot parse is a daemon that does not
# come up after the next reboot.
SSHD_BEFORE=$(mktemp)
SSHD_OURS_BEFORE=$(mktemp)
cat "$SSHD_CONFIG" > "$SSHD_BEFORE"

if [ -f "$SSHD_OURS" ]; then
    cat "$SSHD_OURS" > "$SSHD_OURS_BEFORE"
    HAD_OURS=yes
else
    HAD_OURS=no
fi

install -d -m 0755 "$SSHD_DROPIN_DIR"
cat > "$SSHD_OURS" <<'CONF'
# Written by docker/bootstrap.sh, and named to be read first: sshd uses the
# first value it reads for each of these.
PasswordAuthentication no
KbdInteractiveAuthentication no
PermitRootLogin prohibit-password
CONF
chmod 0644 "$SSHD_OURS"

# The directory counts only if the main file includes it, and comes first
# only if it does so before saying anything else.
if [ "$(awk '!/^[[:space:]]*(#|$)/ { print tolower($1) " " $2; exit }' "$SSHD_CONFIG")" != "include $SSHD_DROPIN_DIR/*.conf" ]; then
    {
        echo "Include $SSHD_DROPIN_DIR/*.conf"
        awk -v ours="$SSHD_DROPIN_DIR/*.conf" '!(tolower($1) == "include" && $2 == ours && NF == 2)' "$SSHD_BEFORE"
    } > "$SSHD_CONFIG"
fi

if ! sshd -t -f "$SSHD_CONFIG"; then
    cat "$SSHD_BEFORE" > "$SSHD_CONFIG"

    if [ "$HAD_OURS" = yes ]; then
        cat "$SSHD_OURS_BEFORE" > "$SSHD_OURS"
    else
        rm -f "$SSHD_OURS"
    fi

    rm -f "$SSHD_BEFORE" "$SSHD_OURS_BEFORE"
    echo "sshd не принял новую конфигурацию; всё возвращено как было, sshd не тронут" >&2
    exit 1
fi

rm -f "$SSHD_BEFORE" "$SSHD_OURS_BEFORE"

# A daemon that is not running has nothing to reload, and reads the files
# when it next starts.
systemctl try-reload-or-restart sshd 2>/dev/null || systemctl try-reload-or-restart ssh

# The configuration in effect, asked of sshd itself, for a login from outside
# as root and as the deploy user: a Match block can set these per login, so
# each of the two is asked.
for login in root "$DEPLOY_USER"; do
    arriving="user=$login,host=example.invalid,addr=203.0.113.1,laddr=203.0.113.2,lport=22"
    effective=$(sshd -T -f "$SSHD_CONFIG" -C "$arriving")

    for expected in 'passwordauthentication no' 'kbdinteractiveauthentication no' \
                    'permitrootlogin (prohibit-password|without-password|no)'; do
        if ! printf '%s\n' "$effective" | grep -Eqx "$expected"; then
            echo "итоговая конфигурация sshd для $login не та: в ней нет «$expected»" >&2
            echo "проверьте: sshd -T -C $arriving | grep -E 'authentication|permitrootlogin'" >&2
            exit 1
        fi
    done
done

# One jail, for sshd, reading the journal, which is where sshd logs on a
# systemd machine.
FAIL2BAN_DIR=${FAIL2BAN_DIR:-/etc/fail2ban}

install -d -m 0755 "$FAIL2BAN_DIR/jail.d"
cat > "$FAIL2BAN_DIR/jail.d/shifter.local" <<'CONF'
# Written by docker/bootstrap.sh.
[sshd]
enabled = true
backend = systemd
CONF

systemctl enable fail2ban
systemctl restart fail2ban

# Checked the way sshd is: by asking it. A small machine can take a while.
JAIL=off

for _ in $(seq 1 30); do
    if fail2ban-client status sshd >/dev/null 2>&1; then
        JAIL=on
        break
    fi
    sleep 1
done

if [ "$JAIL" != on ]; then
    echo "fail2ban не поднял jail sshd; проверьте: fail2ban-client status sshd" >&2
    exit 1
fi

# ==== Swap ====

# A 1 GB VPS runs the app comfortably but has no headroom for a surprise.
# Images are built by CI, not here, so this is insurance rather than a
# requirement.
if [ ! -f /swapfile ] && [ "$(free -m | awk '/^Mem:/{print $2}')" -lt 2048 ]; then
    fallocate -l 2G /swapfile
    chmod 600 /swapfile
    mkswap /swapfile
    swapon /swapfile
    grep -q '^/swapfile' /etc/fstab || echo '/swapfile none swap sw 0 0' >> /etc/fstab
fi

echo
echo "готово."
docker --version
docker compose version
echo "пользователь: $DEPLOY_USER"
echo "каталог:      $APP_DIR"
