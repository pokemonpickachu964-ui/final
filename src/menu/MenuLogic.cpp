#include "MenuLogic.h"

MenuFlags compute_menu_flags(const GameState& state)
{
    MenuFlags flags;
    const bool running = state.in_progress();

    flags.resume_enabled  = running;
    flags.restart_enabled = running;

    // Settings / Credits / Quit are always usable.
    flags.settings_enabled = true;
    flags.credits_enabled  = true;
    flags.quit_enabled     = true;
    return flags;
}
