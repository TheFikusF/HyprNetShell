using System.Runtime.InteropServices;

namespace HyprNetShell.Native.Interop;

internal static partial class DesktopAssociationNative
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GError
    {
        public uint Domain;
        public int Code;
        public IntPtr Message;
    }

    private static partial class Gio
    {
        [LibraryImport("gio-2.0", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial IntPtr g_app_info_get_default_for_type(string contentType, int mustSupportUris);

        [LibraryImport("gio-2.0", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial IntPtr g_app_info_get_all_for_type(string contentType);

        [LibraryImport("gio-2.0")]
        internal static partial IntPtr g_app_info_get_id(IntPtr app);

        [LibraryImport("gio-2.0")]
        internal static partial IntPtr g_app_info_get_display_name(IntPtr app);

        [LibraryImport("gio-2.0", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial IntPtr g_desktop_app_info_new(string desktopId);

        [LibraryImport("gio-2.0", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int g_app_info_set_as_default_for_type(IntPtr app, string contentType, out IntPtr error);

        [LibraryImport("gobject-2.0")]
        internal static partial void g_object_unref(IntPtr obj);

        [LibraryImport("glib-2.0")]
        internal static partial void g_list_free(IntPtr list);

        [LibraryImport("glib-2.0")]
        internal static partial void g_error_free(IntPtr error);
    }

    internal static (string? Id, string? Name) GetDefault(string contentType, bool mustSupportUris)
    {
        var app = Gio.g_app_info_get_default_for_type(contentType, mustSupportUris ? 1 : 0);
        if (app == IntPtr.Zero)
        {
            return default;
        }

        try
        {
            return (Marshal.PtrToStringUTF8(Gio.g_app_info_get_id(app)),
                Marshal.PtrToStringUTF8(Gio.g_app_info_get_display_name(app)));
        }
        finally
        {
            Gio.g_object_unref(app);
        }
    }

    internal static bool TrySetDefaults(IReadOnlyList<string> contentTypes, string desktopId, out string? failure)
    {
        var app = Gio.g_desktop_app_info_new(desktopId);
        if (app == IntPtr.Zero)
        {
            failure = $"Could not load desktop entry '{desktopId}'";
            return false;
        }

        try
        {
            for (var index = 0; index < contentTypes.Count; index++)
            {
                var type = contentTypes[index];
                var success = Gio.g_app_info_set_as_default_for_type(app, type, out var error) != 0;
                try
                {
                    if (!success)
                    {
                        var detail = error == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(Marshal.PtrToStructure<GError>(error).Message);
                        failure = $"Could not set '{desktopId}' for '{type}' after updating {index} association(s): {detail ?? "GIO returned no error details"}";
                        return false;
                    }
                }
                finally
                {
                    if (error != IntPtr.Zero)
                    {
                        Gio.g_error_free(error);
                    }
                }
            }

            failure = null;
            return true;
        }
        finally
        {
            Gio.g_object_unref(app);
        }
    }

    internal static HashSet<string> GetHandlers(string contentType)
    {
        var handlers = new HashSet<string>(StringComparer.Ordinal);
        var apps = Gio.g_app_info_get_all_for_type(contentType);
        try
        {
            // GList begins with the data and next pointers. GIO transfers both the list and its elements.
            for (var node = apps; node != IntPtr.Zero; node = Marshal.ReadIntPtr(node, IntPtr.Size))
            {
                var id = Marshal.PtrToStringUTF8(Gio.g_app_info_get_id(Marshal.ReadIntPtr(node)));
                if (!string.IsNullOrEmpty(id))
                {
                    handlers.Add(id);
                }
            }
        }
        finally
        {
            for (var node = apps; node != IntPtr.Zero; node = Marshal.ReadIntPtr(node, IntPtr.Size))
            {
                Gio.g_object_unref(Marshal.ReadIntPtr(node));
            }

            Gio.g_list_free(apps);
        }

        return handlers;
    }
}
