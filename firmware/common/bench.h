#pragma once
#include <stdint.h>
#include <string.h>
#include "bringup.h"

/* One outstanding command per debugger UART. Parser and output are main-loop owned. */
#define BENCH_PAYLOAD 32U
#define BENCH_SIZE (BENCH_PAYLOAD + 5U)

struct bench_parser {
    uint8_t bytes[BENCH_SIZE];
    uint8_t used;
    uint32_t last_ms;
    uint32_t malformed;
    uint32_t rx_resets;
    /* Callback samples the board and optionally pulses its onboard indicator. */
    uint8_t (*gpio)(bool pulse);
    uint8_t (*instrument)(const uint8_t *in, uint8_t length, uint8_t *out);
    bool pulse_active;
    uint32_t pulse_ms;
};

/* Service even if the host disconnects. No header output is controlled. */
static inline bool bench_pulse_expired(struct bench_parser *p, uint32_t now_ms)
{
    if (!p->pulse_active || (uint32_t)(now_ms - p->pulse_ms) < 2000U) return false;
    p->pulse_active = false;
    return true;
}

/* Main loop only. Count recovery events, not individual bytes lost. */
static inline void bench_rx_reset(struct bench_parser *p)
{
    p->used = 0U;
    ++p->rx_resets;
}

static inline void bench_put_u32(uint8_t *dst, uint32_t value)
{
    for (uint8_t i = 0; i < 4U; ++i) {
        dst[i] = (uint8_t)(value >> (8U * i));
    }
}

static inline uint8_t bench_xor(const uint8_t *data, uint8_t n)
{
    uint8_t value = 0;
    for (uint8_t i = 0; i < n; ++i) {
        value ^= data[i];
    }
    return value;
}

/* Return response length, or zero for incomplete, corrupt or unsupported input.
 * configure_rx returns the applied profile or 0xff on failure. */
static inline uint8_t bench_push(struct bench_parser *p, uint8_t b, uint32_t now_ms,
                                 uint8_t board, uint8_t (*configure_rx)(uint8_t),
                                 uint8_t out[BENCH_SIZE])
{
    if (p->used && (uint32_t)(now_ms - p->last_ms) > 200U) {
        ++p->malformed;
        p->used = 0;
    }
    p->last_ms = now_ms;
    uint8_t *in = p->bytes;
    if (p->used == 0U && b != 0xA5U) {
        return 0;
    }
    in[p->used++] = b;
    if (p->used < 4U) {
        return 0;
    }
    uint8_t n = in[3];
    if (n > BENCH_PAYLOAD) {
        ++p->malformed;
        p->used = 0;
        return 0;
    }
    if (p->used < n + 5U) {
        return 0;
    }
    p->used = 0;
    if (bench_xor(in, n + 5U) != 0U) {
        ++p->malformed;
        return 0;
    }

    out[0] = 0xA5U;
    out[1] = in[1] | 0x80U;
    out[2] = in[2];
    if (in[1] == 1U && n == 0U) {
        n = 2;
        out[4] = board;
        out[5] = 1U; /* protocol version */
    } else if (in[1] == 2U || (in[1] == 4U && n == 1U)) {
        memcpy(out + 4, in + 4, n);
    } else if (in[1] == 3U && n == 0U) {
        n = 1;
        out[4] = board;
    } else if (in[1] == 6U && n == 0U && configure_rx != NULL) {
        n = 1;
        out[4] = configure_rx(0xFEU); /* Read current profile without renewing. */
    } else if (in[1] == 5U && n == 1U && in[4] <= 2U && configure_rx != NULL) {
        out[4] = configure_rx(in[4]);
    } else if (in[1] == 7U && n == 0U) {
        /* Fixed snapshot. Bit (command - 1) advertises a bench command. */
        n = 20U;
        out[4] = board;
        out[5] = 1U;
        out[6] = FLASHDOCK_MAJOR;
        out[7] = FLASHDOCK_MINOR;
        out[8] = FLASHDOCK_PATCH;
        out[9] = configure_rx != NULL ? 0x7FU : 0x4FU;
        if (p->gpio != NULL) out[9] |= 0x80U;
        out[10] = BENCH_PAYLOAD;
        out[11] = configure_rx != NULL ? configure_rx(0xFEU) : 0xFEU;
        bench_put_u32(out + 12, now_ms);
        bench_put_u32(out + 16, p->malformed);
        bench_put_u32(out + 20, p->rx_resets);
    } else if (in[1] == 8U && p->gpio != NULL &&
               (n == 0U || (n == 1U && in[4] == 1U))) {
        bool pulse = n == 1U;
        if (pulse) {
            p->pulse_ms = now_ms;
            p->pulse_active = true;
        }
        n = 6U;
        out[4] = board;
        out[5] = p->gpio(pulse);
        bench_put_u32(out + 6, now_ms);
    } else if (in[1] == 9U && p->instrument != NULL && n > 0U) {
        n = p->instrument(in + 4, n, out + 4);
        if (!n || n > BENCH_PAYLOAD) return 0;
    } else {
        return 0;
    }
    out[3] = n;
    out[n + 4U] = bench_xor(out, n + 4U);
    return n + 5U;
}
