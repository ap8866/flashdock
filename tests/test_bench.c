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

static void test_status(void)
{
    struct bench_parser p = {0};
    uint8_t out[BENCH_SIZE];
    const uint8_t stm[] = {
        0xA5, 0x87, 3, 20, 1, 1, 0, 2, 0, 0x7F, 32, 2,
        0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0x62
    };
    const uint8_t nrf[] = {
        0xA5, 0x87, 3, 20, 2, 1, 0, 2, 0, 0x4F, 32, 0xFE,
        0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0, 0, 0, 0, 0, 0xAD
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
    return 0;
}
