#include <assert.h>
#include "../firmware/common/bench.h"

static uint8_t applied;
static uint8_t configure(uint8_t value)
{
    if (value != 0xFEU) applied = value;
    return applied;
}

static uint8_t query(struct bench_parser *p, uint8_t board, uint32_t now, uint8_t *out)
{
    const uint8_t request[] = {0xA5, 7, 3, 0, 0xA1};
    for (uint8_t i = 0; i < 4U; ++i) {
        assert(!bench_push(p, request[i], now, board, board == 1 ? configure : NULL, out));
    }
    return bench_push(p, request[4], now, board, board == 1 ? configure : NULL, out);
}

static uint8_t sample(bool pulse);

static void test_status(void)
{
    struct bench_parser p = {.gpio = sample};
    uint8_t out[BENCH_SIZE];
    const uint8_t stm[] = {
        0xA5, 0x87, 3, 20, 1, 1, 0, 3, 0, 0xFF, 32, 2,
        0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0xE3
    };
    const uint8_t nrf[] = {
        0xA5, 0x87, 3, 20, 2, 1, 0, 3, 0, 0xCF, 32, 0xFE,
        0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0x2C
    };
    applied = 2;
    assert(query(&p, 1, 0x12345678, out) == sizeof(stm));
    assert(!memcmp(out, stm, sizeof(stm)) && applied == 2);
    assert(query(&p, 2, 0x12345678, out) == sizeof(nrf));
    assert(!memcmp(out, nrf, sizeof(nrf)));
    const uint8_t invalid[] = {
        0xA5, 7, 3, 0, 0, /* bad checksum */
        0xA5, 7, 3, 33, /* excessive size */
        0xA5, 7, 3, 1, 0, 0xA0, /* unexpected payload */
        0xA5, 7 /* partial, times out across tick rollover */
    };
    for (uint8_t i = 0; i < sizeof(invalid); ++i) {
        assert(!bench_push(&p, invalid[i], UINT32_MAX-100U, 1, configure, out));
    }
    assert(query(&p, 1, 101, out) == 25 && out[16] == 3 && out[20] == 0);
    assert(!bench_push(&p, 0xA5, 102, 1, configure, out));
    bench_rx_reset(&p);
    assert(query(&p, 1, 103, out) == 25 && out[16] == 3 && out[20] == 1);
    assert(applied == 2 && !bench_xor(out, 25));
}

static unsigned pulses;
static uint8_t sample(bool pulse)
{
    if (pulse) ++pulses;
    return pulse ? 0x14U : 0x04U;
}

static void test_gpio(void)
{
    struct bench_parser p = {.gpio = sample};
    uint8_t out[BENCH_SIZE];
    const uint8_t bad[] = {0xA5,8,2,1,1,0, 0xA5,8,2,1,2,0xAC};
    const uint8_t pulse[] = {0xA5,8,2,1,1,0xAF};
    const uint8_t read[] = {0xA5,8,3,0,0xAE};
    struct bench_parser unsupported = {0};
    assert(query(&unsupported, 2, 11, out) == 25 && out[9] == 0x4F);
    for (size_t i = 0; i < sizeof(pulse); ++i) {
        assert(!bench_push(&unsupported, pulse[i], 11, 2, NULL, out));
    }
    for (size_t i = 0; i < sizeof(bad); ++i) {
        assert(!bench_push(&p, bad[i], 20, 2, NULL, out));
    }
    assert(!pulses && !p.pulse_active);
    uint8_t size = 0;
    for (size_t i = 0; i < sizeof(pulse); ++i) {
        size = bench_push(&p, pulse[i], UINT32_MAX-999U, 2, NULL, out);
    }
    assert(size == 11 && out[1] == 0x88 && out[4] == 2 && out[5] == 0x14);
    assert(!bench_xor(out, size) && pulses == 1 && p.pulse_active);
    for (size_t i = 0; i < sizeof(read); ++i) size = bench_push(&p, read[i], 999, 2, NULL, out);
    assert(size == 11 && out[5] == 4 && out[6] == 0xE7 && out[7] == 3 && pulses == 1);
    assert(!bench_pulse_expired(&p, 999));
    assert(bench_pulse_expired(&p, 1000));
    assert(!bench_pulse_expired(&p, 1001));
}

int main(void)
{
    struct bench_parser p = {0};
    uint8_t out[BENCH_SIZE];
    uint8_t cmd[BENCH_SIZE] = {0xA5, 2, 0x11};
    for (uint8_t n = 0; n <= BENCH_PAYLOAD; ++n) {
        cmd[3] = n;
        cmd[n + 4] = bench_xor(cmd, n + 4);
        for (uint8_t i = 0; i < n + 4; ++i) {
            assert(!bench_push(&p, cmd[i], 10, 1, configure, out));
        }
        assert(bench_push(&p, cmd[n + 4], 10, 1, configure, out) == n + 5);
        assert(out[1] == 0x82 && !bench_xor(out, n + 5));
        assert(!memcmp(cmd + 2, out + 2, n + 2));
    }
    uint8_t config[] = {0xA5, 5, 3, 1, 2, 0};
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], 20, 1, configure, out));
    assert(!applied);
    config[5] = bench_xor(config, 5);
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], 30, 2, NULL, out));
    for (uint8_t i = 0; i < 6; ++i) assert(!bench_push(&p, config[i], i ? 300 : 40, 1, configure, out));
    assert(!applied);
    for (uint8_t i = 0; i < 6; ++i) bench_push(&p, config[i], 400, 1, configure, out);
    assert(applied == 2 && out[1] == 0x85);
    test_status();
    test_gpio();
    return 0;
}
