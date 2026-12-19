#include <assert.h>
#include "../firmware/common/instrument.h"

static struct instrument state;

static uint8_t drain(const uint8_t *input, uint8_t size, uint8_t *out)
{
    assert(input[0] == 2 && size == 1);
    return instrument_page(&state, out, true, false);
}

static void test_ring(void)
{
    state.config.mode = FD_UART_AB;
    state.running = true;
    state.started = UINT32_MAX-4999U;
    assert(!instrument_expired(&state, 4999U));
    assert(instrument_expired(&state, 5000U));
    state.head = state.tail = UINT32_MAX-1U;
    for (uint32_t i=0; i<FD_CAPACITY+1U; ++i)
        instrument_put(&state, i, 1U+(i&1U), (uint8_t)i);
    assert(state.dropped == 1U);
    struct bench_parser parser = {.instrument = drain};
    uint8_t out[BENCH_SIZE];
    const uint8_t request[] = {0xA5,9,7,1,2,0xA8};
    for (uint32_t j=0; j<FD_CAPACITY; j+=4U) {
        uint8_t n = 0;
        for (size_t i=0; i<sizeof(request); ++i)
            n = bench_push(&parser,request[i],1,1,NULL,out);
        assert(n == 37 && out[1] == 0x89 && out[2] == 7 && out[3] == 32);
        assert(bench_xor(out,n) == 0U && out[5] == FD_UART_AB && out[6] == 1U);
        assert(out[7] == (j+4U < FD_CAPACITY) && out[8] == 1U);
        for (uint8_t i=0; i<4; ++i) {
            uint8_t *p = &out[12+6*i];
            assert(p[0] == (uint8_t)(j+i) && p[1] == (j+i)/256U);
            assert(p[4] == 1U+(i&1U) && p[5] == (uint8_t)(j+i));
        }
    }
    assert(state.head == state.tail);
    assert(instrument_page(&state,out,true,false) == 8U);
    instrument_put(&state,123,0x82,8);
    assert(instrument_page(&state,out,false,true) == 8U && out[2] == 3 && out[3] == 1);
    assert(instrument_page(&state,out,true,false) == 14U && out[12] == 0x82 && out[13] == 8);
}

int main(void)
{
    struct instrument_config c;
    uint8_t vectors[][8] = {
        {1,1,1,1}, {1,2,1,2}, {1,3,2,1}, {1,4}, {1,5,3},
        {1,6,0,0,232,3}, {1,7,0x48,2,10,0,0}, {1,8,2,0,25,0,0x9F},
        {1,9,0x48,0,0,0,9,0xE6}, {1,10,0,0,0,0,0xAA,0x55},
        {1,11,1,0,100,0,0xFF,15}, {1,12,0,50,0x10,0x27}
    };
    for (uint8_t i=0; i<12U; ++i) {
        uint8_t length = i<6U || i==11U ? 6U : (i<8U ? 7U : 8U);
        assert(instrument_decode(&c,vectors[i],length) && c.mode==i+1);
        assert(instrument_authorize(c.mode,true,true,true) == FD_BUSY);
        assert(instrument_authorize(c.mode,false,false,true) == (i>=6 ? FD_LOCKED : FD_OK));
        assert(instrument_authorize(c.mode,false,true,false) == (i>=6 ? FD_LOCKED : FD_OK));
        assert(instrument_authorize(c.mode,false,true,true) == FD_OK);
        assert(!instrument_decode(&c,vectors[i],5));
        assert(!instrument_decode(&c,vectors[i],23));
    }
    uint8_t invalid[][8] = {
        {1,13}, {1,3,0,1}, {1,4,1}, {1,5,4}, {1,6,0,0,233,3},
        {1,7,0x78,2,10}, {1,7,0x48,17,10}, {1,8,0,0,25},
        {1,9,0x48}, {1,10,0}, {1,11,0,0,1,0,0,16}, {1,12,0,100,20}
    };
    for (size_t i=0; i<sizeof(invalid)/sizeof(invalid[0]); ++i)
        assert(!instrument_decode(&c,invalid[i],i==10U ? 8U : 6U));
    assert(instrument_decode(&c,vectors[8],8));
    uint8_t cursor = 0U;
    instrument_write(&c,&cursor,3,true);
    assert(instrument_next(&c,&cursor)==0xE6 && cursor==0);
    instrument_write(&c,&cursor,42,false);
    assert(instrument_next(&c,&cursor)==0xE6 && instrument_next(&c,&cursor)==42);
    assert(instrument_decode(&c,vectors[10],8));
    assert(instrument_wave(&c,8)==4095 && instrument_wave(&c,24)==0);
    c.parameter=2;
    assert(instrument_wave(&c,16)==4095 && instrument_wave(&c,32)==0);
    c.parameter=0;
    assert(instrument_wave(&c,27)==4095);
    test_ring();
    return 0;
}
