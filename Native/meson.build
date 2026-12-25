project(
    'hypr_layer',
    'c', 'cpp',
    version: '0.1.0',
    default_options: ['c_std=c11', 'cpp_std=c++17', 'warning_level=2'],
)

cc = meson.get_compiler('c')
# Managed and AOT builds use the same checksum-verified static dependencies.
python = find_program('python3')
run_command(python, files('../scripts/build-static-libraries.py'), '--zxing-only', check: true)
zxing = meson.get_compiler('cpp').find_library('ZXing',
    dirs: meson.project_source_root() / 'build/zxing/lib', static: true)
qr_includes = include_directories('build/zxing/include', is_system: true)
both_libraries('hypr_qr', 'hypr_qr.cpp', include_directories: qr_includes,
    dependencies: zxing, link_args: ['-Wl,--exclude-libs,libZXing.a'], install: false)
wayland_client = dependency('wayland-client')
vulkan = dependency('vulkan', version: '>= 1.3')
xkbcommon = dependency('xkbcommon')
pam = dependency('pam')
polkit_agent = dependency('polkit-agent-1')
wireplumber = dependency('wireplumber-0.5', version: '>= 0.5.0', required: false)
threads = dependency('threads')
libm = cc.find_library('m', required: true)

run_command(python, files('../scripts/build-static-libraries.py'), '--ncnn-only', check: true)
ncnn = meson.get_compiler('cpp').find_library('ncnn',
    dirs: meson.project_source_root() / 'build/ncnn/lib', static: true)
ocr_includes = include_directories('build/ncnn/include/ncnn', is_system: true)
both_libraries('hypr_ocr', 'hypr_ocr.cpp', include_directories: ocr_includes,
    dependencies: [ncnn, threads, libm], link_args: ['-Wl,--exclude-libs,libncnn.a'], install: false)

wayland_scanner = find_program('wayland-scanner')
wayland_protocols = dependency('wayland-protocols', version: '>= 1.32')
wayland_protocols_dir = wayland_protocols.get_variable(pkgconfig: 'pkgdatadir')
layer_shell_xml = files('protocols/wlr-layer-shell-unstable-v1.xml')
session_lock_xml = files('protocols/ext-session-lock-v1.xml')
image_capture_source_xml = files('protocols/ext-image-capture-source-v1.xml')
image_copy_capture_xml = files('protocols/ext-image-copy-capture-v1.xml')
data_control_xml = files('protocols/ext-data-control-v1.xml')
foreign_toplevel_xml = files('protocols/ext-foreign-toplevel-list-v1.xml')

layer_shell_header = custom_target(
    'wlr-layer-shell-client-header',
    input: layer_shell_xml,
    output: 'wlr-layer-shell-unstable-v1-client-protocol.h',
    command: [wayland_scanner, 'client-header', '@INPUT@', '@OUTPUT@'],
)

layer_shell_code = custom_target(
    'wlr-layer-shell-private-code',
    input: layer_shell_xml,
    output: 'wlr-layer-shell-unstable-v1-protocol.c',
    command: [wayland_scanner, 'private-code', '@INPUT@', '@OUTPUT@'],
)

session_lock_header = custom_target(
    'ext-session-lock-client-header',
    input: session_lock_xml,
    output: 'ext-session-lock-v1-client-protocol.h',
    command: [wayland_scanner, 'client-header', '@INPUT@', '@OUTPUT@'],
)

session_lock_code = custom_target(
    'ext-session-lock-private-code',
    input: session_lock_xml,
    output: 'ext-session-lock-v1-protocol.c',
    command: [wayland_scanner, 'private-code', '@INPUT@', '@OUTPUT@'],
)

capture_protocols = []
foreach protocol_definition : [
    ['ext-idle-notify-v1', files(wayland_protocols_dir / 'staging/ext-idle-notify/ext-idle-notify-v1.xml')],
    [
        'cursor-shape-v1',
        files(wayland_protocols_dir / 'staging/cursor-shape/cursor-shape-v1.xml'),
    ],
    [
        'tablet-v2',
        files(wayland_protocols_dir / 'unstable/tablet/tablet-unstable-v2.xml'),
    ],
    ['ext-foreign-toplevel-list-v1', foreign_toplevel_xml],
    ['ext-image-capture-source-v1', image_capture_source_xml],
    ['ext-image-copy-capture-v1', image_copy_capture_xml],
    ['ext-data-control-v1', data_control_xml],
    ['hyprland-ctm-control-v1', files('protocols/hyprland-ctm-control-v1.xml')],
    [
        'hyprland-toplevel-mapping-v1',
        files('protocols/hyprland-toplevel-mapping-v1.xml'),
    ],
    [
        'wlr-foreign-toplevel-management-unstable-v1',
        files('protocols/wlr-foreign-toplevel-management-unstable-v1.xml'),
    ],
]
    protocol_name = protocol_definition[0]
    protocol = protocol_definition[1]
    capture_protocols += custom_target(
        protocol_name + '-client-header',
        input: protocol,
        output: protocol_name + '-client-protocol.h',
        command: [wayland_scanner, 'client-header', '@INPUT@', '@OUTPUT@'],
    )
    capture_protocols += custom_target(
        protocol_name + '-private-code',
        input: protocol,
        output: protocol_name + '-protocol.c',
        command: [wayland_scanner, 'private-code', '@INPUT@', '@OUTPUT@'],
    )
endforeach

hypr_layer_sources = [
    'hypr_layer.c',
    'hypr_vulkan.c',
    'hypr_wallpaper.c',
    'hypr_temperature.c',
    'thumbnail_pool.c',
    'hypr_lock.c',
    'hypr_polkit.c',
    'hypr_su.c',
    layer_shell_header,
    layer_shell_code,
    session_lock_header,
    session_lock_code,
    capture_protocols,
]
hypr_layer_dependencies = [
    wayland_client,
    vulkan,
    xkbcommon,
    pam,
    polkit_agent,
    threads,
    libm,
]
hypr_layer_include_directories = include_directories('.')

shared_library(
    'hypr_layer',
    hypr_layer_sources,
    dependencies: hypr_layer_dependencies,
    include_directories: hypr_layer_include_directories,
    install: true,
)

static_library(
    'hypr_layer',
    hypr_layer_sources,
    dependencies: hypr_layer_dependencies,
    include_directories: hypr_layer_include_directories,
    install: false,
)

if wireplumber.found()
    shared_library(
        'hypr_audio',
        ['hypr_audio.c'],
        dependencies: [wireplumber, threads, libm],
        include_directories: hypr_layer_include_directories,
        install: false,
    )
    static_library(
        'hypr_audio',
        ['hypr_audio.c'],
        dependencies: [wireplumber, threads, libm],
        include_directories: hypr_layer_include_directories,
        install: false,
    )
endif

thumbnail_pool_test = executable(
    'thumbnail_pool_test',
    ['tests/thumbnail_pool_test.c', 'thumbnail_pool.c'],
    dependencies: threads,
    include_directories: hypr_layer_include_directories,
)
test('thumbnail-pool', thumbnail_pool_test, timeout: 120)
benchmark('thumbnail-pool', thumbnail_pool_test, args: ['--benchmark'], timeout: 120)

# Keep the source outside Native/tests, whose local ignore rules exclude new files.
temperature_test = executable(
    'temperature_test',
    ['temperature_test.c', capture_protocols],
    dependencies: [wayland_client, libm],
    include_directories: hypr_layer_include_directories,
    c_args: ['-UNDEBUG', '-Wall', '-Wextra', '-Wpedantic', '-Werror'],
)
test('temperature', temperature_test, timeout: 10)

wallpaper_memory_test = executable(
    'wallpaper_memory_test',
    ['wallpaper_memory_test.c', layer_shell_header, layer_shell_code],
    dependencies: wayland_client,
    include_directories: hypr_layer_include_directories,
    c_args: ['-UNDEBUG', '-Wall', '-Wextra', '-Wpedantic', '-Werror'],
    link_args: [
        '-Wl,--wrap=wl_proxy_marshal_flags',
        '-Wl,--wrap=wl_proxy_get_version',
        '-Wl,--wrap=wl_proxy_add_listener',
        '-Wl,--wrap=wl_proxy_destroy',
        '-Wl,--wrap=wl_display_dispatch_pending',
        '-Wl,--wrap=wl_display_prepare_read',
        '-Wl,--wrap=wl_display_flush',
    ],
)
test('wallpaper-memory', wallpaper_memory_test, timeout: 30)
