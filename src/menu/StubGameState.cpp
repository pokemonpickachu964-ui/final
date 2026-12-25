#include "StubGameState.h"

#include <utility>

StubGameState::StubGameState(std::string settings_path)
    : settings_path_(std::move(settings_path))
{
    reload_settings();
}

void StubGameState::begin_game()
{
    in_progress_ = true;
}

void StubGameState::end_game()
{
    in_progress_ = false;
}

bool StubGameState::in_progress() const
{
    return in_progress_;
}

bool StubGameState::resume()
{
    if (!in_progress_)
    {
        ++rejected_calls_;
        return false;
    }
    ++resume_calls_;
    return true;
}

bool StubGameState::restart()
{
    if (!in_progress_)
    {
        ++rejected_calls_;
        return false;
    }
    ++restart_calls_;
    return true;
}

void StubGameState::set_sound(bool enabled)
{
    settings_.sound = enabled;
    save_settings();
}

void StubGameState::set_music(bool enabled)
{
    settings_.music = enabled;
    save_settings();
}

bool StubGameState::sound_enabled() const
{
    return settings_.sound;
}

bool StubGameState::music_enabled() const
{
    return settings_.music;
}

bool StubGameState::reload_settings()
{
    Settings loaded{};
    const bool ok = Settings::load(settings_path_, loaded);
    settings_ = loaded;
    return ok;
}

bool StubGameState::save_settings() const
{
    return Settings::save(settings_path_, settings_);
}
