#pragma once

#include "GameState.h"

// ---------------------------------------------------------------------------
// MenuLogic — the menu's behaviour, with no ImGui and no rendering.
//
// Keeping this separate means the disabled-state rules and the button actions
// can be unit-tested with a plain compiler, while MainMenu.cpp only draws.
// ---------------------------------------------------------------------------

enum class MenuPanel
{
    None = 0,
    Settings,
    Credits,
};

// Which buttons are interactive. Resume and Restart are only meaningful while a
// game is in progress; Settings and Credits are always available; Quit always is.
struct MenuFlags
{
    bool resume_enabled  = false;
    bool restart_enabled = false;
    bool settings_enabled = true;
    bool credits_enabled  = true;
    bool quit_enabled     = true;
};

MenuFlags compute_menu_flags(const GameState& state);

class MenuModel
{
public:
    explicit MenuModel(GameState& state) : state_(&state) {}

    // ---- panels ----------------------------------------------------------
    MenuPanel panel() const          { return panel_; }
    void open(MenuPanel panel)       { panel_ = panel; }
    void close_panel()               { panel_ = MenuPanel::None; }

    // ---- button actions --------------------------------------------------
    // Each returns true if the action took effect, so the UI can stay dumb.
    bool activate_resume()  { return state_->resume(); }
    bool activate_restart() { return state_->restart(); }

    // Audio toggles are applied immediately and persisted by the GameState.
    void set_sound(bool on) { state_->set_sound(on); }
    void set_music(bool on) { state_->set_music(on); }
    bool sound() const      { return state_->sound_enabled(); }
    bool music() const      { return state_->music_enabled(); }

    void activate_quit()    { quit_requested_ = true; }
    bool quit_requested() const { return quit_requested_; }

    MenuFlags flags() const { return compute_menu_flags(*state_); }
    const GameState& state() const { return *state_; }

private:
    GameState* state_;
    MenuPanel  panel_ = MenuPanel::None;
    bool       quit_requested_ = false;
};
