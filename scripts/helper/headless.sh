#!/usr/bin/env bash
#
# Headless support for the PSBBN Definitive Project scripts
#
# SPDX-License-Identifier: GPL-3.0-or-later
#
# This program is free software: you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation, either version 3 of the License, or
# (at your option) any later version.
#
# This program is distributed in the hope that it will be useful,
# but WITHOUT ANY WARRANTY; without even the implied warranty of
# MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
# GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License
# along with this program.  If not, see <https://www.gnu.org/licenses/>.
#
# Sourced by every script. With PSBBN_HEADLESS=1 a front end (for example the
# Windows GUI in gui/) can drive the installers without a terminal:
#
#   - every question is answered from an environment variable named
#     PSBBN_ANSWER_<KEY> instead of the keyboard
#   - "press any key" pauses, screen clears and banners are skipped
#   - machine-readable lines starting with "@@PSBBN:" report what happens
#
# Without PSBBN_HEADLESS the scripts behave exactly as before.

HEADLESS=0
[[ "${PSBBN_HEADLESS:-0}" == "1" ]] && HEADLESS=1

declare -A _HEADLESS_ASKED

# Counts the errors a script reported with error_msg. The headless task runners of the media installer
# and the extras use it to tell a failed task from a finished one, because the menu functions
# themselves do not return a reliable status.
HEADLESS_ERRORS=0

# ask KEY VARIABLE PROMPT
# Interactive: shows PROMPT and reads a line into VARIABLE.
# Headless:    stores $PSBBN_ANSWER_<KEY> in VARIABLE. A missing answer, or one
#              the script rejects and asks for again, ends the script instead
#              of looping forever.
ask() {
    local _key="$1" _var="$2" _prompt="$3"
    local _env="PSBBN_ANSWER_${_key}"

    if [[ "$HEADLESS" != "1" ]]; then
        read -rp "$_prompt" "$_var"
        return
    fi

    if [[ -n "${_HEADLESS_ASKED[$_key]:-}" ]]; then
        echo "@@PSBBN:error:The answer for ${_key} was not accepted: ${!_env:-}"
        exit 65
    fi
    _HEADLESS_ASKED[$_key]=1

    if [[ -z "${!_env+x}" ]]; then
        echo "@@PSBBN:error:No answer was supplied for ${_key}"
        exit 64
    fi

    printf -v "$_var" '%s' "${!_env}"
    echo "@@PSBBN:answer:${_key}=${!_env}"
}

# pause_key PROMPT
# Waits for a key press. Does nothing in headless mode.
pause_key() {
    [[ "$HEADLESS" == "1" ]] && return 0
    read -n 1 -s -r -p "$1" </dev/tty
}

if [[ "$HEADLESS" == "1" ]]; then
    # There is no screen to clear.
    clear() { :; }
fi

# ask_each KEY VARIABLE PROMPT
#   Like ask, for a question that is legitimately asked once per item (for example once per movie).
#   The same answer is used every time.
ask_each() {
    unset "_HEADLESS_ASKED[$1]"
    ask "$@"
}

# find_ps2_drive
#   Prints the block device of the PS2 drive (the disk that holds the exFAT partition labelled OPL).
#   A front end that already knows the disk sets PSBBN_DEVICE, so that a second PS2 drive
#   attached at the same time can never be picked by accident.
find_ps2_drive() {
    if [[ -n "${PSBBN_DEVICE:-}" && -b "${PSBBN_DEVICE}" ]]; then
        echo "${PSBBN_DEVICE}"
        return 0
    fi
    sudo blkid -t TYPE=exfat | grep OPL | awk -F: '{print $1}' | sed 's/[0-9]*$//'
}
