#pragma once

// ---------------------------------------------------------------------------
// GameState — the only surface the menu is allowed to talk to.
//
// This is a *new* interface introduced for the vision-assistant work. It
// deliberately has no relationship to the existing game-memory code
// (Offsets.h, Memory.*, GameManager.*): the menu must never touch those.
//
// A real implementation would sit on top of whatever game/session object the
// host application owns; StubGameState is a self-contained implementation used
// for development and tests.
// ---------------------------------------------------------------------------

class GameState
{
public:
    virtual ~GameState() = default;

    // ---- session state ---------------------------------------------------
    // True while a game is in progress (i.e. Resume/Restart are meaningful).
    virtual bool in_progress() const = 0;

    // ---- actions ---------------------------------------------------------
    // Each returns true when the action was actually performed. When no game
    // is in progress, resume()/restart() return false and do nothing.
    virtual bool resume()  = 0;
    virtual bool restart() = 0;

    // ---- audio settings --------------------------------------------------
    virtual void set_sound(bool enabled) = 0;
    virtual void set_music(bool enabled) = 0;
    virtual bool sound_enabled() const   = 0;
    virtual bool music_enabled() const   = 0;
};
