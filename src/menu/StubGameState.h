#pragma once

#include "GameState.h"
#include "Settings.h"

#include <string>

// ---------------------------------------------------------------------------
// StubGameState — self-contained implementation of GameState.
//
// It owns no game logic: it only records what the menu asked for, so the menu
// can be developed, demonstrated and tested without a running game. The host
// application is expected to replace it with a real implementation later.
//
// Persistence: audio toggles are written to a Settings file immediately, so the
// state survives a restart. The in-progress flag is intentionally NOT persisted
// (a fresh process has no game in progress).
// ---------------------------------------------------------------------------

class StubGameState final : public GameState
{
public:
    explicit StubGameState(std::string settings_path = Settings::default_path());

    // ---- test/demonstration controls (not part of GameState) -------------
    void begin_game();   // simulate a game starting
    void end_game();     // simulate a game finishing

    // ---- GameState -------------------------------------------------------
    bool in_progress() const override;

    bool resume() override;
    bool restart() override;

    void set_sound(bool enabled) override;
    void set_music(bool enabled) override;
    bool sound_enabled() const override;
    bool music_enabled() const override;

    // ---- introspection for tests / diagnostics ---------------------------
    int resume_calls() const   { return resume_calls_; }
    int restart_calls() const  { return restart_calls_; }
    int rejected_calls() const { return rejected_calls_; }
    const std::string& settings_path() const { return settings_path_; }

    // Re-read the settings file and apply it (used at start-up).
    bool reload_settings();
    bool save_settings() const;

private:
    std::string settings_path_;
    Settings    settings_{};
    bool        in_progress_   = false;
    int         resume_calls_  = 0;
    int         restart_calls_ = 0;
    int         rejected_calls_ = 0;
};
