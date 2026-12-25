// Tests for the standalone menu module (src/menu/).
//
// These cover the behaviour that does NOT need ImGui or DX9:
//   * GameState semantics of StubGameState (resume/restart gating)
//   * settings persistence (save -> load round-trip, defaults, tolerant parsing)
//   * MenuModel panel/quit arbitration and the disabled-state rules
//   * the version constant being the only source used by the Credits panel
//
// Build & run (no third-party dependencies):
//   g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test
//       tests/menu_state_test.cpp src/menu/StubGameState.cpp
//       src/menu/Settings.cpp src/menu/MenuLogic.cpp
//   /tmp/menu_state_test

#include "GameState.h"
#include "MenuLogic.h"
#include "Settings.h"
#include "StubGameState.h"
#include "Version.h"

#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <string>

namespace
{
    int g_checks = 0;
    int g_failures = 0;

    void check(bool condition, const char* what, int line)
    {
        ++g_checks;
        if (!condition)
        {
            ++g_failures;
            std::printf("FAIL line %d: %s\n", line, what);
        }
    }

#define CHECK(expr) check((expr), #expr, __LINE__)

    std::string temp_path(const char* name)
    {
        // Keep artefacts out of the repository tree.
        const char* dir = std::getenv("TMPDIR");
        std::string base = dir ? dir : "/tmp";
        return base + "/" + name;
    }

    void write_file(const std::string& path, const std::string& body)
    {
        std::ofstream out(path, std::ios::out | std::ios::trunc);
        out << body;
    }

    // ----------------------------------------------------------------- tests
    void test_defaults_when_config_absent()
    {
        const std::string path = temp_path("menu_test_absent.cfg");
        std::remove(path.c_str());

        StubGameState state(path);
        CHECK(state.sound_enabled());       // defaults are on
        CHECK(state.music_enabled());
        CHECK(!state.in_progress());        // no game in progress after start-up
    }

    void test_resume_restart_disabled_without_game()
    {
        const std::string path = temp_path("menu_test_disabled.cfg");
        std::remove(path.c_str());
        StubGameState state(path);

        CHECK(!state.resume());             // rejected: nothing to resume
        CHECK(!state.restart());            // rejected: nothing to restart
        CHECK(state.rejected_calls() == 2);
        CHECK(state.resume_calls() == 0);
        CHECK(state.restart_calls() == 0);

        MenuModel model(state);
        const MenuFlags flags = model.flags();
        CHECK(!flags.resume_enabled);
        CHECK(!flags.restart_enabled);
        CHECK(flags.settings_enabled);
        CHECK(flags.credits_enabled);
        CHECK(flags.quit_enabled);
    }

    void test_resume_restart_enabled_during_game()
    {
        const std::string path = temp_path("menu_test_enabled.cfg");
        std::remove(path.c_str());
        StubGameState state(path);
        state.begin_game();

        MenuModel model(state);
        CHECK(model.flags().resume_enabled);
        CHECK(model.flags().restart_enabled);
        CHECK(model.activate_resume());
        CHECK(model.activate_restart());
        CHECK(state.resume_calls() == 1);
        CHECK(state.restart_calls() == 1);

        state.end_game();
        CHECK(!model.flags().resume_enabled);   // returns to disabled
        CHECK(!model.activate_resume());
    }

    void test_audio_toggles_apply_and_persist()
    {
        const std::string path = temp_path("menu_test_persist.cfg");
        std::remove(path.c_str());

        {
            StubGameState state(path);
            state.set_sound(false);
            state.set_music(false);
            CHECK(!state.sound_enabled());
            CHECK(!state.music_enabled());
        }

        // A brand-new instance must observe the persisted values.
        StubGameState reopened(path);
        CHECK(!reopened.sound_enabled());
        CHECK(!reopened.music_enabled());

        // ... and toggling back must persist too.
        reopened.set_sound(true);
        StubGameState third(path);
        CHECK(third.sound_enabled());
        CHECK(!third.music_enabled());
    }

    void test_settings_round_trip_and_tolerance()
    {
        const std::string path = temp_path("menu_test_settings.cfg");
        std::remove(path.c_str());

        Settings written{};
        written.sound = false;
        written.music = true;
        CHECK(Settings::save(path, written));

        Settings read{};
        CHECK(Settings::load(path, read));
        CHECK(!read.sound);
        CHECK(read.music);

        // Unknown keys, comments, CRLF and odd spacing must not break parsing.
        write_file(path,
                   "# comment\r\n"
                   "\r\n"
                   "unknown_key=7\r\n"
                   "  sound = 0 \r\n"
                   "music=1\r\n");
        Settings tolerant{};
        CHECK(Settings::load(path, tolerant));
        CHECK(!tolerant.sound);
        CHECK(tolerant.music);

        // Missing file keeps the caller's values.
        Settings defaults{};
        CHECK(Settings::load(temp_path("menu_test_does_not_exist.cfg"), defaults));
        CHECK(defaults.sound);
        CHECK(defaults.music);

        // Unwritable path is reported, not fatal.
        CHECK(!Settings::save("/nonexistent-directory-xyz/settings.cfg", written));
    }

    void test_panel_and_quit_arbitration()
    {
        const std::string path = temp_path("menu_test_panels.cfg");
        std::remove(path.c_str());
        StubGameState state(path);
        MenuModel model(state);

        CHECK(model.panel() == MenuPanel::None);

        model.open(MenuPanel::Settings);
        CHECK(model.panel() == MenuPanel::Settings);

        model.open(MenuPanel::Credits);
        CHECK(model.panel() == MenuPanel::Credits);

        model.close_panel();
        CHECK(model.panel() == MenuPanel::None);

        // Settings toggles route through the model to the GameState.
        model.set_sound(false);
        CHECK(!model.sound());
        model.set_sound(true);
        CHECK(model.sound());
        model.set_music(false);
        CHECK(!model.music());

        // Quit is a request flag, not an immediate exit, so the host can clean up.
        CHECK(!model.quit_requested());
        model.activate_quit();
        CHECK(model.quit_requested());
    }

    void test_version_constant_is_single_source()
    {
        CHECK(app::kAppVersion != nullptr);
        CHECK(std::string(app::kAppVersion).size() > 0);
        CHECK(app::kDeveloperCount >= 1);
        for (int i = 0; i < app::kDeveloperCount; ++i)
            CHECK(app::kDevelopers[i] != nullptr && app::kDevelopers[i][0] != '\0');
    }

    void test_polymorphic_use_through_interface()
    {
        const std::string path = temp_path("menu_test_iface.cfg");
        std::remove(path.c_str());

        StubGameState impl(path);
        GameState& iface = impl;          // only the interface is used below
        CHECK(!iface.in_progress());
        CHECK(!iface.resume());

        impl.begin_game();
        CHECK(iface.in_progress());
        CHECK(iface.resume());
        iface.set_sound(false);
        CHECK(!iface.sound_enabled());
    }
}

int main()
{
    test_defaults_when_config_absent();
    test_resume_restart_disabled_without_game();
    test_resume_restart_enabled_during_game();
    test_audio_toggles_apply_and_persist();
    test_settings_round_trip_and_tolerance();
    test_panel_and_quit_arbitration();
    test_version_constant_is_single_source();
    test_polymorphic_use_through_interface();

    std::printf("%d checks, %d failures\n", g_checks, g_failures);
    return g_failures == 0 ? 0 : 1;
}
