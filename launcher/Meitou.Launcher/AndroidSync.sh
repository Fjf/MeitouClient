#!/system/bin/sh
# meitou-sync: copies the staged tree into the app's internal files dir, run as the app through run-as
# (launcher/Meitou.Launcher/AndroidSync.sh, docs/android-port.md "Content tiers"). $1 is the staged tree on the
# external dir, $2 the destination under the app's files dir (run-as opens with the files dir as its root).
#
# One line per file: "SKIP <rel>" for one already there at the same size (resume; mtime across the external dir's
# fuse mount is not trustworthy, size is), "COPY <rel>" for one copied, "FAIL <rel>" for one that failed. The final
# "MEITOU-SYNC <copied> <skipped> <failed>" line is what the launcher reads; the counts live in a temp list file
# because a find-piped while would run in a subshell and lose them. A base file the staged pack mod also carries is
# skipped: the pack overrides it and the phone install drops what the pack replaces (the docs' Tier C).
# A file whose name holds a newline is not handled (game content has none).

S="$1"
D="$2"
LIST="$D/.meitou-sync.list"

if [ ! -d "$S" ]; then
    echo "MEITOU-SYNC 0 0 1 no staging at $S"
    exit 1
fi

PACK="$S/kenshi/mods/MeitouMobilePack"

find "$S" -type f > "$LIST" || {
    echo "MEITOU-SYNC 0 0 1 find failed"
    exit 1
}

copied=0
skipped=0
failed=0

while IFS= read -r p; do
    r=${p#"$S/"}

    case "$r" in
        kenshi/data/*)
            if [ -f "$PACK/${r#kenshi/data/}" ]; then
                echo "SKIP $r"
                skipped=$((skipped + 1))
                continue
            fi
            ;;
    esac

    d="$D/$r"
    s=$(wc -c <"$p" 2>/dev/null)

    if [ -f "$d" ] && [ "$(wc -c <"$d" 2>/dev/null)" = "$s" ]; then
        echo "SKIP $r"
        skipped=$((skipped + 1))
        continue
    fi

    mkdir -p "$(dirname "$d")"
    if cp "$p" "$d" 2>/dev/null; then
        echo "COPY $r"
        copied=$((copied + 1))
    else
        echo "FAIL $r"
        failed=$((failed + 1))
    fi
done <"$LIST"

rm -f "$LIST"
echo "MEITOU-SYNC $copied $skipped $failed"
[ "$failed" -gt 0 ] && exit 1
exit 0
