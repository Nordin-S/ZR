#include <hyprland/src/plugins/PluginAPI.hpp>

#include <stdexcept>

inline HANDLE PHANDLE = nullptr;

// What zr-host and the plugin speak to each other. zr-host uses the plugin only if this matches its own, so a
// stale plugin left loaded after an update falls back to the capture/uinput paths instead of misbehaving.
constexpr int PROTOCOL = 1;

APICALL EXPORT std::string PLUGIN_API_VERSION() {
    return HYPRLAND_API_VERSION;
}

APICALL EXPORT PLUGIN_DESCRIPTION_INFO PLUGIN_INIT(HANDLE handle) {
    PHANDLE = handle;

    // Headers from a different Hyprland build mean struct layouts may differ; loading would corrupt the compositor.
    if (std::string{__hyprland_api_get_hash()} != __hyprland_api_get_client_hash()) {
        HyprlandAPI::addNotification(PHANDLE, "[zr] built against different Hyprland headers, refusing to load", CHyprColor{1.0, 0.2, 0.2, 1.0}, 5000);
        throw std::runtime_error("[zr] version mismatch");
    }

    // On Hyprland's own IPC socket (`hyprctl zr version`), which zr-host already talks to.
    HyprlandAPI::registerHyprCtlCommand(PHANDLE,
                                        SHyprCtlCommand{
                                            .name  = "zr",
                                            .exact = false,
                                            .fn    = [](eHyprCtlOutputFormat, std::string request) -> std::string {
                                                if (request == "zr version")
                                                    return std::format(R"({{"plugin": "zr-hypr", "protocol": {}}})", PROTOCOL);
                                                return "zr: unknown request (try: zr version)";
                                            },
                                        });

    HyprlandAPI::addNotification(PHANDLE, "[zr] loaded", CHyprColor{0.2, 1.0, 0.2, 1.0}, 3000);
    return {"zr", "XR desktop bridge", "zr", "0.1.0"};
}

APICALL EXPORT void PLUGIN_EXIT() {}
