#pragma once
#include "bench.h"

/* A single bounded capture per STM32. Times are 100 ns ticks since Start. */
enum instrument_mode {
    FD_IDLE, FD_UART_A, FD_UART_B, FD_UART_AB, FD_I2C_TRACE, FD_SPI_TRACE,
    FD_ADC, FD_I2C_MASTER, FD_SPI_MASTER, FD_I2C_SENSOR, FD_SPI_SENSOR, FD_DAC, FD_PWM
};
enum instrument_result { FD_OK, FD_INVALID, FD_LOCKED, FD_BUSY, FD_HARDWARE, FD_NACK, FD_TIMEOUT };
enum { FD_CAPACITY = 4096, FD_LEASE_MS = 10000, FD_PAGE = 4 };

struct instrument_config {
    uint8_t mode, parameter, option;
    uint16_t rate;
    uint8_t length, data[16];
};
struct instrument_point { uint32_t time; uint8_t key, value; };
struct instrument {
    struct instrument_config config;
    uint32_t started;
    volatile bool running;
    volatile uint8_t fault;
    volatile uint32_t head, tail, dropped;
    volatile struct instrument_point points[FD_CAPACITY];
};

static inline bool instrument_decode(struct instrument_config *c, const uint8_t *in, uint8_t n)
{
    if (n < 6U || n > 22U || in[0] != 1U) return false;
    *c = (struct instrument_config){0};
    c->mode = in[1];
    c->parameter = in[2];
    c->option = in[3];
    c->rate = (uint16_t)(in[4] | ((uint16_t)in[5] << 8));
    c->length = n - 6U;
    memcpy(c->data, in + 6, c->length);
    uint8_t p = c->parameter, o = c->option;
    bool address = p >= 8U && p <= 0x77U;
    bool bus_rate = c->rate == 10U || c->rate == 25U;
    switch (c->mode) {
    case FD_UART_A: case FD_UART_B: case FD_UART_AB:
        return p >= 1U && p <= 2U && o >= 1U && o <= 2U && !c->rate && n == 6U;
    case FD_I2C_TRACE: case FD_SPI_TRACE:
        return p <= (c->mode == FD_SPI_TRACE ? 3U : 0U) && !o && !c->rate && n == 6U;
    case FD_ADC:
        return !p && !o && c->rate >= 1U && c->rate <= 1000U && n == 6U;
    case FD_I2C_MASTER:
        return address && o <= 16U && (o || c->length) && bus_rate;
    case FD_SPI_MASTER:
        return p <= 3U && !o && c->length && bus_rate;
    case FD_I2C_SENSOR:
        return address && !o && c->length && !c->rate;
    case FD_SPI_SENSOR:
        return p <= 3U && !o && c->length && !c->rate;
    case FD_DAC:
        return p <= 2U && !o && c->rate >= 1U && c->rate <= 500U && c->length == 2U && c->data[1] < 16U;
    case FD_PWM:
        return !p && o >= 1U && o <= 99U && c->rate >= 20U && c->rate <= 10000U && n == 6U;
    default: return false;
    }
}

static inline uint8_t instrument_authorize(uint8_t mode, bool busy, bool fixture, bool user_pressed)
{
    if (busy) return FD_BUSY;
    if (mode >= FD_I2C_MASTER && (!fixture || !user_pressed)) return FD_LOCKED;
    return FD_OK;
}

static inline bool instrument_expired(const struct instrument *s, uint32_t now)
{
    return s->running && (uint32_t)(now - s->started) >= FD_LEASE_MS;
}

/* Producers are either main only or equal-priority, non-nesting IRQs. Publish head last. */
static inline void instrument_put(struct instrument *s, uint32_t tick, uint8_t key, uint8_t value)
{
    uint32_t head = s->head;
    if (head - s->tail >= FD_CAPACITY) {
        ++s->dropped;
        return;
    }
    s->points[head % FD_CAPACITY] = (struct instrument_point){tick, key, value};
    s->head = head + 1U;
}

/* Main is the sole consumer. Draining a page does not renew the output lease. */
static inline uint8_t instrument_page(struct instrument *s, uint8_t *out, bool drain, bool unlocked)
{
    uint8_t n = 8U;
    uint32_t end = s->head;
    out[0] = s->fault;
    out[1] = s->config.mode;
    out[2] = s->running ? 1U : 0U;
    if (unlocked) out[2] |= 2U;
    bench_put_u32(out + 4, s->dropped);
    while (drain && s->tail != end && n < 8U + FD_PAGE * 6U) {
        struct instrument_point point = s->points[s->tail % FD_CAPACITY];
        bench_put_u32(out + n, point.time);
        out[n+4] = point.key;
        out[n+5] = point.value;
        n += 6U;
        ++s->tail;
    }
    out[3] = s->tail != s->head ? 1U : 0U;
    return n;
}

/* Shared cyclic byte source for sensor reads and SPI FIFO preload. */
static inline uint8_t instrument_next(const struct instrument_config *c, uint8_t *cursor)
{
    uint8_t value = c->data[*cursor];
    *cursor = (uint8_t)((*cursor + 1U) % c->length);
    return value;
}

static inline void instrument_write(struct instrument_config *c, uint8_t *cursor,
                                    uint8_t value, bool pointer)
{
    if (pointer) *cursor = value % c->length;
    else {
        c->data[*cursor] = value;
        *cursor = (uint8_t)((*cursor + 1U) % c->length);
    }
}

/* 32 equally spaced samples per cycle. Codes are unsigned 12-bit. */
static inline uint16_t instrument_wave(const struct instrument_config *c, uint8_t phase)
{
    static const uint8_t sine[32] = {
        128,152,176,198,218,234,245,253,255,253,245,234,218,198,176,152,
        128,103,79,57,37,21,10,2,0,2,10,21,37,57,79,103
    };
    uint32_t peak = c->data[0] | ((uint32_t)c->data[1] << 8);
    phase &= 31U;
    if (c->parameter == 0U) return (uint16_t)peak;
    if (c->parameter == 1U) return (uint16_t)(peak * sine[phase] / 255U);
    return (uint16_t)(peak * (phase <= 16U ? phase : 32U-phase) / 16U);
}
