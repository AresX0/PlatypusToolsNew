_pre_vcs() {
    do_pacman_install libva || return 1
    if [[ -d "$LOCALBUILDDIR/ffmpeg-git/.git" ]]; then
        touch "$LOCALBUILDDIR/ffmpeg-git/custom_updated" || return 1
    fi
}

_pre_configure() {
    local patch
    for patch in "$LOCALBUILDDIR/ffmpeg-zmq-loopback.patch" "$LOCALBUILDDIR/ffmpeg-legacy-codecs.patch"; do
        if git apply --reverse --check "$patch" >/dev/null 2>&1; then
            continue
        fi
        if ! git apply --check "$patch" || ! git apply "$patch"; then
            printf '%s\n' "Failed to apply FFmpeg patch: $patch" >&2
            touch "$LOCALBUILDDIR/compilation_failed"
            return 1
        fi
    done
}
