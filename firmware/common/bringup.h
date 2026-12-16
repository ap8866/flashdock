#pragma once

#include <stdbool.h>
#include <stdint.h>

#define FLASHDOCK_VERSION "0.1.0"

/* Input is logical pressed, independent of board polarity. Zero-init at boot. */
struct button_filter {
    uint32_t changed_ms;
    bool sample;
    bool stable;
};

static inline bool button_pressed(struct button_filter *button, bool pressed, uint32_t now_ms)
{
    if (pressed != button->sample) {
        button->sample = pressed;
        button->changed_ms = now_ms;
    }
    if (button->stable != pressed && (uint32_t)(now_ms - button->changed_ms) >= 30U) {
        button->stable = pressed;
        return pressed;
    }
    return false;
}
