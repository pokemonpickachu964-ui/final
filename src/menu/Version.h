#pragma once

// Single source of truth for the application version shown in Credits.
// Nothing else in the project may hardcode a version string.

namespace app
{
    inline constexpr const char* kAppVersion = "0.2.0";

    // Developer credits, shown by the Credits panel in the main menu.
    // Kept next to the version so the two cannot drift apart.
    inline constexpr const char* kDevelopers[] = {
        "Arena.ai Agent Mode (Phase 2 baseline)",
    };
    inline constexpr int kDeveloperCount =
        static_cast<int>(sizeof(kDevelopers) / sizeof(kDevelopers[0]));

    inline constexpr const char* kAppTitle = "8 Ball Pool Vision Assistant";
}
