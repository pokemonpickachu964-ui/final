#include "MainMenu.h"

#include "Version.h"

#include "imgui.h"

namespace
{
    constexpr float kMenuWidth          = 320.0f;
    constexpr const char* kMenuTitle    = "8 Ball Pool Vision Assistant";
    constexpr const char* kSettingsTitle = "Settings##panel";
    constexpr const char* kCreditsTitle  = "Credits##panel";
}

bool MainMenu::draw(MenuModel& model, bool* p_open)
{
    bool open = true;
    ImGui::SetNextWindowSize(ImVec2(kMenuWidth, 0.0f), ImGuiCond_FirstUseEver);
    if (!ImGui::Begin(kMenuTitle, p_open ? p_open : &open,
                      ImGuiWindowFlags_AlwaysAutoResize | ImGuiWindowFlags_NoCollapse))
    {
        ImGui::End();
        return false;
    }

    draw_main_buttons(model);

    // Panels are drawn inline underneath the buttons rather than as separate
    // windows, so the menu stays a single, simple surface.
    switch (model.panel())
    {
    case MenuPanel::Settings:
        ImGui::Separator();
        draw_settings_panel(model);
        break;
    case MenuPanel::Credits:
        ImGui::Separator();
        draw_credits_panel(model);
        break;
    case MenuPanel::None:
    default:
        break;
    }

    ImGui::End();

    if (p_open)
        return *p_open;
    return true;
}

void MainMenu::draw_main_buttons(MenuModel& model)
{
    const MenuFlags flags = model.flags();
    constexpr ImVec2 kButtonSize(200.0f, 0.0f);

    // ---- Resume ----------------------------------------------------------
    ImGui::BeginDisabled(!flags.resume_enabled);
    if (ImGui::Button("Resume", kButtonSize))
        model.activate_resume();
    ImGui::EndDisabled();
    if (!flags.resume_enabled && ImGui::IsItemHovered(ImGuiHoveredFlags_AllowWhenDisabled))
        ImGui::SetTooltip("No game in progress");

    // ---- Restart ---------------------------------------------------------
    ImGui::BeginDisabled(!flags.restart_enabled);
    if (ImGui::Button("Restart", kButtonSize))
        model.activate_restart();
    ImGui::EndDisabled();
    if (!flags.restart_enabled && ImGui::IsItemHovered(ImGuiHoveredFlags_AllowWhenDisabled))
        ImGui::SetTooltip("No game in progress");

    // ---- Settings --------------------------------------------------------
    ImGui::BeginDisabled(!flags.settings_enabled);
    if (ImGui::Button("Settings", kButtonSize))
        model.open(model.panel() == MenuPanel::Settings ? MenuPanel::None : MenuPanel::Settings);
    ImGui::EndDisabled();

    // ---- Credits ---------------------------------------------------------
    ImGui::BeginDisabled(!flags.credits_enabled);
    if (ImGui::Button("Credits", kButtonSize))
        model.open(model.panel() == MenuPanel::Credits ? MenuPanel::None : MenuPanel::Credits);
    ImGui::EndDisabled();

    // ---- Quit ------------------------------------------------------------
    ImGui::BeginDisabled(!flags.quit_enabled);
    if (ImGui::Button("Quit", kButtonSize))
        model.activate_quit();
    ImGui::EndDisabled();
}

void MainMenu::draw_settings_panel(MenuModel& model)
{
    ImGui::TextUnformatted(kSettingsTitle);
    ImGui::TextDisabled("Changes are saved immediately to %s", "8ballpool_vision.cfg");

    bool sound = model.sound();
    if (ImGui::Checkbox("Sound", &sound))
        model.set_sound(sound);

    bool music = model.music();
    if (ImGui::Checkbox("Background music", &music))
        model.set_music(music);

    if (ImGui::Button("Back"))
        model.close_panel();
}

void MainMenu::draw_credits_panel(MenuModel& model)
{
    ImGui::TextUnformatted(kCreditsTitle);
    ImGui::Text("%s", app::kAppTitle);
    ImGui::Text("Version %s", app::kAppVersion);   // single source of truth
    ImGui::Separator();
    ImGui::TextUnformatted("Developers:");
    for (int i = 0; i < app::kDeveloperCount; ++i)
        ImGui::BulletText("%s", app::kDevelopers[i]);

    ImGui::Separator();
    ImGui::TextDisabled("Image-only baseline; no game connection.");

    if (ImGui::Button("Back"))
        model.close_panel();
}
