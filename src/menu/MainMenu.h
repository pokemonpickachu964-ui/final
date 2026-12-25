#pragma once

#include "MenuLogic.h"

// ---------------------------------------------------------------------------
// MainMenu — the ImGui main menu (five buttons + Settings/Credits panels).
//
// Rendering target: the repository's existing Dear ImGui copy (src/ImGui,
// version "1.88 WIP") on the existing DX9/Win32 backends, exactly like the
// project's current Menu.cpp. This file only needs imgui.h, so it can be
// syntax-checked on any platform even though the real renderer is Windows-only.
//
// NOTE: this module must never include or call the game-memory code
// (Offsets.h, Memory.*, GameManager.*, Prediction.*, GUI.*).
// ---------------------------------------------------------------------------

class MainMenu
{
public:
    // Draw the menu for one frame. `model` owns the behaviour; the caller keeps
    // it alive across frames. Returns true while the menu stays open.
    // If `p_open` is non-null it behaves like a standard ImGui window close
    // button target.
    static bool draw(MenuModel& model, bool* p_open = nullptr);

private:
    static void draw_main_buttons(MenuModel& model);
    static void draw_settings_panel(MenuModel& model);
    static void draw_credits_panel(MenuModel& model);
};
