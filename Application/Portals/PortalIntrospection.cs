namespace HyprNetShell.Application.Portals;

internal static class PortalIntrospection
{
    private const string INTROSPECTABLE = """
        <interface name="org.freedesktop.DBus.Introspectable">
          <method name="Introspect"><arg name="xml_data" type="s" direction="out"/></method>
        </interface>
        """;

    private const string COMMON_INPUTS = """
        <arg name="handle" type="o" direction="in"/>
        <arg name="app_id" type="s" direction="in"/>
        <arg name="parent_window" type="s" direction="in"/>
        """;

    private const string OPTIONS = """<arg name="options" type="a{sv}" direction="in"/>""";
    private const string RESPONSE = """<arg name="response" type="u" direction="out"/>""";
    private const string RESULTS = """<arg name="results" type="a{sv}" direction="out"/>""";
    private const string TITLE = """<arg name="title" type="s" direction="in"/>""";

    // Keep signatures aligned with the org.freedesktop.impl.portal interface XML.
    internal const string DESKTOP = $$"""
        <node>
          {{INTROSPECTABLE}}
          <interface name="org.freedesktop.DBus.Properties">
            <method name="Get">
              <arg name="interface_name" type="s" direction="in"/>
              <arg name="property_name" type="s" direction="in"/>
              <arg name="value" type="v" direction="out"/>
            </method>
            <method name="GetAll">
              <arg name="interface_name" type="s" direction="in"/>
              <arg name="props" type="a{sv}" direction="out"/>
            </method>
            <method name="Set">
              <arg name="interface_name" type="s" direction="in"/>
              <arg name="property_name" type="s" direction="in"/>
              <arg name="value" type="v" direction="in"/>
            </method>
          </interface>
          <interface name="org.freedesktop.impl.portal.Inhibit">
            <method name="Inhibit">{{COMMON_INPUTS}}<arg name="flags" type="u" direction="in"/>{{OPTIONS}}</method>
            <method name="CreateMonitor">
              <arg name="handle" type="o" direction="in"/>
              <arg name="session_handle" type="o" direction="in"/>
              <arg name="app_id" type="s" direction="in"/>
              <arg name="window" type="s" direction="in"/>
              {{RESPONSE}}
            </method>
            <method name="QueryEndResponse"><arg name="session_handle" type="o" direction="in"/></method>
            <signal name="StateChanged"><arg type="o" name="session_handle"/><arg type="a{sv}" name="state"/></signal>
          </interface>
          <interface name="org.freedesktop.impl.portal.Screenshot">
            <method name="Screenshot">{{COMMON_INPUTS}}{{OPTIONS}}{{RESPONSE}}{{RESULTS}}</method>
            <method name="PickColor">{{COMMON_INPUTS}}{{OPTIONS}}{{RESPONSE}}{{RESULTS}}</method>
            <property name="version" type="u" access="read">
              <annotation name="org.freedesktop.DBus.Property.EmitsChangedSignal" value="const"/>
            </property>
          </interface>
          <interface name="org.freedesktop.impl.portal.FileChooser">
            <method name="OpenFile">{{COMMON_INPUTS}}{{TITLE}}{{OPTIONS}}{{RESPONSE}}{{RESULTS}}</method>
            <method name="SaveFile">{{COMMON_INPUTS}}{{TITLE}}{{OPTIONS}}{{RESPONSE}}{{RESULTS}}</method>
            <method name="SaveFiles">{{COMMON_INPUTS}}{{TITLE}}{{OPTIONS}}{{RESPONSE}}{{RESULTS}}</method>
          </interface>
          <interface name="org.freedesktop.impl.portal.AppChooser">
            <method name="ChooseApplication">
              {{COMMON_INPUTS}}
              <arg name="choices" type="as" direction="in"/>
              {{OPTIONS}}{{RESPONSE}}{{RESULTS}}
            </method>
            <method name="UpdateChoices">
              <arg name="handle" type="o" direction="in"/>
              <arg name="choices" type="as" direction="in"/>
            </method>
          </interface>
          <interface name="org.freedesktop.impl.portal.Wallpaper">
            <method name="SetWallpaperURI">
              {{COMMON_INPUTS}}
              <arg name="uri" type="s" direction="in"/>
              {{OPTIONS}}{{RESPONSE}}
            </method>
          </interface>
        </node>
        """;

    internal const string SESSION = $$"""
        <node>
          {{INTROSPECTABLE}}
          <interface name="org.freedesktop.impl.portal.Session">
            <method name="Close"/>
            <signal name="Closed"/>
            <property name="version" type="u" access="read"/>
          </interface>
        </node>
        """;

    internal const string REQUEST = $$"""
        <node>
          {{INTROSPECTABLE}}
          <interface name="org.freedesktop.impl.portal.Request">
            <method name="Close"/>
          </interface>
        </node>
        """;
}
