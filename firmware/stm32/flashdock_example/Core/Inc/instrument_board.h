#pragma once
#include "../../../../common/instrument.h"

/* Default build must never drive an expansion pin. Fixture images require a
 * separate build and a USER-button confirmation at the time of each start. */
#ifndef FD_FIXTURE_OUTPUTS
#define FD_FIXTURE_OUTPUTS 0
#endif

uint8_t fd_command(const uint8_t *input, uint8_t length, uint8_t *out);
void fd_stop(void);
void fd_service(uint32_t now);
bool fd_owns_uart(void);
uint8_t configure_monitor(uint8_t profile);

#if FD_FIXTURE_OUTPUTS
uint8_t fixture_start(struct instrument *s);
void fixture_stop(uint8_t mode);
void fixture_dac_tick(void);
#endif
