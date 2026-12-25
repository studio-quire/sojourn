/* A WinSparkle.dll that does nothing, for our own unpacked copy of Meta's XR Simulator (local/xrsim, docs/vr.md >
   Testing without a headset): the real one looks for updates each time the simulator starts and puts its windows, and
   once an installer, on the person's screen. `python tools/xrsim.py quiet` builds it and puts it in the real one's place.

   Every function the real one exports (v207.1's), though the simulator's companion imports only 13: a missing one would
   stop it starting. The callbacks it's given are never called, so nothing here ever asks the companion to shut down.
   No imports of its own (-nostdlib). Written by Claude Opus 5.6, 2026-12-24. */

#define API __declspec(dllexport)

/* what xrsim.py looks for in the file, to tell this from the real one */
API const char sojourn_standin[] = "sojourn-winsparkle-stand-in";

#define NOTHING(name) API void win_sparkle_##name(void) {}
#define SAYS(type, name, value) API type win_sparkle_##name(void) { return value; }

/* x64 has one calling convention, in which the caller clears the arguments, so these can ignore theirs */
NOTHING(init)
NOTHING(cleanup)
NOTHING(check_update_with_ui)
NOTHING(check_update_with_ui_and_install)
NOTHING(check_update_without_ui)
NOTHING(clear_http_headers)
NOTHING(set_app_build_version)
NOTHING(set_app_details)
NOTHING(set_appcast_url)
NOTHING(set_automatic_check_for_updates)
NOTHING(set_can_shutdown_callback)
NOTHING(set_config_methods)
NOTHING(set_did_find_update_callback)
NOTHING(set_did_not_find_update_callback)
NOTHING(set_error_callback)
NOTHING(set_http_header)
NOTHING(set_lang)
NOTHING(set_langid)
NOTHING(set_registry_path)
NOTHING(set_shutdown_request_callback)
NOTHING(set_update_cancelled_callback)
NOTHING(set_update_check_interval)
SAYS(int, set_dsa_pub_pem, 1)                  /* 1: the key was taken */
SAYS(int, get_automatic_check_for_updates, 0)  /* off */
SAYS(int, get_update_check_interval, 86400)
SAYS(long long, get_last_check_time, -1)       /* -1: never looked */

int __stdcall DllMain(void *module, unsigned long reason, void *reserved) { return 1; }
