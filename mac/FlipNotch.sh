#!/bin/bash
# FlipNotch for Mac (Apple Silicon): switches the monitor input straight over the cable (DDC/CI),
# like the Windows app. Uses m1ddc (open source, from Homebrew) to talk to the monitor.
CONF="$HOME/.flipnotch-inputs"
T='with title "FlipNotch"'
msg() { osascript -e "display dialog \"$1\" buttons {\"OK\"} default button 1 with icon caution $T" >/dev/null 2>&1; }

DDC=""
for p in /opt/homebrew/bin/m1ddc /usr/local/bin/m1ddc "$(command -v m1ddc 2>/dev/null)"; do [ -x "$p" ] && { DDC="$p"; break; }; done
if [ -z "$DDC" ]; then
  b=$(osascript -e "button returned of (display dialog \"FlipNotch needs the free tool m1ddc to talk to the monitor.\n\n1. Install Homebrew from brew.sh (if you don't have it)\n2. In Terminal run:   brew install m1ddc\n3. Open FlipNotch again.\" buttons {\"Copy command\", \"OK\"} default button 1 $T)" 2>/dev/null)
  [ "$b" = "Copy command" ] && printf 'brew install m1ddc' | pbcopy
  exit 0
fi

# ask which socket a computer is plugged into; prints the input code, fails if cancelled
ask() {
  case "$(osascript -e "choose from list {\"HDMI 1\", \"HDMI 2\", \"DisplayPort 1\", \"DisplayPort 2\", \"USB-C\", \"VGA\", \"DVI\"} with prompt \"Which socket on the monitor is the $1 plugged into?\" $T" 2>/dev/null)" in
    "HDMI 1") echo 17;; "HDMI 2") echo 18;; "DisplayPort 1") echo 15;; "DisplayPort 2") echo 16;; "USB-C") echo 27;; "VGA") echo 1;; "DVI") echo 3;; *) return 1;;
  esac
}

# first run: the input showing now is the Mac's (asked if the monitor can't say); the PC's is asked
if [ ! -f "$CONF" ]; then
  MAC=$("$DDC" get input 2>/dev/null | tr -dc '0-9')
  [[ "$MAC" =~ ^[1-9][0-9]*$ ]] || MAC=$(ask Mac) || exit 0
  PC=$(ask PC) || exit 0
  [ "$PC" = "$MAC" ] && { msg "The PC and the Mac can't use the same socket. Open FlipNotch and choose again."; exit 1; }
  printf 'PC=%s\nMAC=%s\n' "$PC" "$MAC" > "$CONF"
fi
PC=$(sed -n 's/^PC=//p' "$CONF"); MAC=$(sed -n 's/^MAC=//p' "$CONF")
[[ "$PC" =~ ^[0-9]+$ && "$MAC" =~ ^[0-9]+$ ]] || { rm -f "$CONF"; msg "Settings were damaged and have been reset. Open FlipNotch again."; exit 1; }

b=$(osascript -e "button returned of (display dialog \"Switch the monitor to:\" buttons {\"Cancel\", \"Mac\", \"PC\"} default button \"PC\" cancel button \"Cancel\" $T)" 2>/dev/null) || exit 0
[ "$b" = "PC" ] && code=$PC || code=$MAC
if ! "$DDC" set input "$code" >/dev/null 2>&1; then
  msg "The monitor did not accept the command.\n\nCheck that DDC/CI is ON in the monitor's menu. DDC often does not pass through VGA adapters, docks or hubs: an HDMI or USB-C/DisplayPort cable works best."
fi
