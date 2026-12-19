#pragma once

#include <stdbool.h>
#include <stdint.h>

#define FLASHDOCK_MAJOR 0
#ifndef FLASHDOCK_MINOR
#define FLASHDOCK_MINOR 3
#endif
#define FLASHDOCK_PATCH 0
#define FLASHDOCK_STR_INNER(v) #v
#define FLASHDOCK_STR(v) FLASHDOCK_STR_INNER(v)
#define FLASHDOCK_VERSION FLASHDOCK_STR(FLASHDOCK_MAJOR) "." FLASHDOCK_STR(FLASHDOCK_MINOR) "." FLASHDOCK_STR(FLASHDOCK_PATCH)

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
