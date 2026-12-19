#include "main.h"
#include "instrument_board.h"

#if FD_FIXTURE_OUTPUTS
/* Isolated, single-controller fixture only. Timed GPIO transfers deliberately
 * run slowly. Interrupts can extend the specified minimum half-period. */
#define SDA GPIO_PIN_0
#define SCL GPIO_PIN_1
#define CS GPIO_PIN_11
#define SCK GPIO_PIN_12
#define MISO GPIO_PIN_13
#define MOSI GPIO_PIN_14

static struct instrument *session;
static uint32_t half_ticks;
static uint8_t cursor, phase;
static bool pointer_pending;

static void delay_half(void)
{
    uint32_t then = TIM2->CNT;
    while ((uint32_t)(TIM2->CNT - then) < half_ticks) {}
}

static void pins(GPIO_TypeDef *port, uint16_t mask, uint32_t mode, uint32_t af)
{
    GPIO_InitTypeDef setup = {.Pin = mask, .Mode = mode, .Alternate = af,
                              .Pull = GPIO_NOPULL, .Speed = GPIO_SPEED_FREQ_LOW};
    HAL_GPIO_Init(port, &setup);
}

static bool raise_clock(void)
{
    GPIOF->BSRR = SCL;
    uint32_t then = TIM2->CNT;
    while (!(GPIOF->IDR & SCL))
        if ((uint32_t)(TIM2->CNT - then) >= 10000U) return false;
    delay_half();
    return true;
}

static bool i2c_start(void)
{
    GPIOF->BSRR = SDA;
    delay_half();
    if (!raise_clock() || !(GPIOF->IDR & SDA)) return false;
    GPIOF->BRR = SDA;
    delay_half();
    GPIOF->BRR = SCL;
    return true;
}

/* Transmit MSB first. A released SDA during a read samples the target. */
static bool i2c_bit(bool release, bool *high)
{
    if (release) GPIOF->BSRR = SDA;
    else GPIOF->BRR = SDA;
    delay_half();
    if (!raise_clock()) return false;
    *high = (GPIOF->IDR & SDA) != 0U;
    GPIOF->BRR = SCL;
    return true;
}

static uint8_t i2c_byte(uint8_t value, bool read, bool last)
{
    uint8_t received = 0;
    bool high;
    for (uint8_t mask = 128U; mask; mask >>= 1U) {
        if (!i2c_bit(read || (value & mask), &high)) return FD_TIMEOUT;
        if (high) received |= mask;
    }
    if (!i2c_bit(!read || last, &high)) return FD_TIMEOUT;
    instrument_put(session, TIM2->CNT, read ? 2U : 1U, read ? received : value);
    return !read && high ? FD_NACK : FD_OK;
}

static uint8_t i2c_transfer(const struct instrument_config *c)
{
    if ((GPIOF->IDR & (SDA | SCL)) != (SDA | SCL)) return FD_HARDWARE;
    GPIOF->BSRR = SDA | SCL;
    pins(GPIOF, SDA | SCL, GPIO_MODE_OUTPUT_OD, 0);
    uint8_t result = FD_OK;
    if (c->length) {
        if (!i2c_start()) return FD_TIMEOUT;
        result = i2c_byte(c->parameter << 1, false, false);
        for (uint8_t i = 0; !result && i < c->length; ++i)
            result = i2c_byte(c->data[i], false, false);
    }
    if (!result && c->option) {
        if (!i2c_start()) return FD_TIMEOUT;
        result = i2c_byte((c->parameter << 1) | 1U, false, false);
        for (uint8_t i = 0; !result && i < c->option; ++i)
            result = i2c_byte(0U, true, i+1U == c->option);
    }
    GPIOF->BRR = SDA;
    delay_half();
    if (!raise_clock()) return FD_TIMEOUT;
    GPIOF->BSRR = SDA;
    delay_half();
    return result;
}

static void spi_transfer(const struct instrument_config *c)
{
    bool idle = (c->parameter & 2U) != 0U;
    bool late = (c->parameter & 1U) != 0U;
    GPIOE->BSRR = CS;
    HAL_GPIO_WritePin(GPIOE, SCK, idle ? GPIO_PIN_SET : GPIO_PIN_RESET);
    pins(GPIOE, CS | MOSI | SCK, GPIO_MODE_OUTPUT_PP, 0);
    pins(GPIOE, MISO, GPIO_MODE_INPUT, 0);
    delay_half();
    GPIOE->BRR = CS;
    delay_half();
    for (uint8_t i = 0; i < c->length; ++i) {
        uint8_t rx = 0;
        for (uint8_t mask = 128U; mask; mask >>= 1U) {
            if (late) HAL_GPIO_WritePin(GPIOE, SCK, idle ? GPIO_PIN_RESET : GPIO_PIN_SET);
            HAL_GPIO_WritePin(GPIOE, MOSI, (c->data[i] & mask) ? GPIO_PIN_SET : GPIO_PIN_RESET);
            delay_half();
            HAL_GPIO_WritePin(GPIOE, SCK, idle == late ? GPIO_PIN_SET : GPIO_PIN_RESET);
            if (GPIOE->IDR & MISO) rx |= mask;
            delay_half();
            if (!late) HAL_GPIO_WritePin(GPIOE, SCK, idle ? GPIO_PIN_SET : GPIO_PIN_RESET);
        }
        instrument_put(session, TIM2->CNT, 1U, c->data[i]);
        instrument_put(session, TIM2->CNT, 2U, rx);
    }
    delay_half();
    GPIOE->BSRR = CS;
    delay_half();
}

static void enable_irq(IRQn_Type irq)
{
    HAL_NVIC_ClearPendingIRQ(irq);
    HAL_NVIC_SetPriority(irq, 6U, 0U);
    HAL_NVIC_EnableIRQ(irq);
}

static void i2c_sensor(const struct instrument_config *c)
{
    __HAL_RCC_I2C2_CLK_ENABLE();
    pins(GPIOF, SDA | SCL, GPIO_MODE_AF_OD, GPIO_AF4_I2C2);
    I2C2->OAR1 = I2C_OAR1_OA1EN | ((uint32_t)c->parameter << 1);
    I2C2->CR1 = I2C_CR1_PE | I2C_CR1_ADDRIE | I2C_CR1_RXIE | I2C_CR1_TXIE |
                I2C_CR1_STOPIE | I2C_CR1_NACKIE | I2C_CR1_ERRIE;
    enable_irq(I2C2_EV_IRQn);
    enable_irq(I2C2_ER_IRQn);
}

void I2C2_ER_IRQHandler(void)
{
    I2C2->CR1 = 0;
    session->fault = FD_HARDWARE;
}

void I2C2_EV_IRQHandler(void)
{
    struct instrument_config *c = &session->config;
    uint32_t status = I2C2->ISR;
    if (status & I2C_ISR_RXNE) {
        uint8_t value = (uint8_t)I2C2->RXDR;
        instrument_write(c, &cursor, value, pointer_pending);
        pointer_pending = false;
        instrument_put(session, TIM2->CNT, 1U, value);
    }
    if (status & I2C_ISR_NACKF) I2C2->ICR = I2C_ICR_NACKCF;
    if (status & I2C_ISR_STOPF) I2C2->ICR = I2C_ICR_STOPCF;
    if (status & I2C_ISR_ADDR) {
        pointer_pending = !(status & I2C_ISR_DIR);
        I2C2->ICR = I2C_ICR_ADDRCF;
    }
    if (status & I2C_ISR_TXIS) {
        uint8_t value = instrument_next(c, &cursor);
        I2C2->TXDR = value;
        instrument_put(session, TIM2->CNT, 2U, value);
    }
}

static void preload(void)
{
    const struct instrument_config *c = &session->config;
    for (uint8_t i = 0; i < 16U && (SPI4->SR & SPI_SR_TXP); ++i) {
        *(__IO uint8_t *)&SPI4->TXDR = instrument_next(c, &cursor);
    }
}

void SPI4_IRQHandler(void)
{
    uint32_t status = SPI4->SR;
    if (status & (SPI_SR_OVR | SPI_SR_UDR)) {
        SPI4->IER = 0;
        session->fault = FD_HARDWARE;
        return;
    }
    if (status & SPI_SR_RXP) {
        uint8_t value = *(__IO uint8_t *)&SPI4->RXDR;
        instrument_put(session, TIM2->CNT, 1U, value);
        preload();
    }
}

static void spi_sensor(uint8_t mode)
{
    __HAL_RCC_SPI4_CLK_ENABLE();
    pins(GPIOE, CS | MOSI | MISO | SCK, GPIO_MODE_AF_PP, GPIO_AF5_SPI4);
    SPI4->CFG1 = 7U; /* 8 bits, one frame per FIFO threshold */
    SPI4->CFG2 = ((mode & 2U) ? SPI_CFG2_CPOL : 0U) | ((mode & 1U) ? SPI_CFG2_CPHA : 0U);
    SPI4->IER = SPI_IER_RXPIE | SPI_IER_OVRIE | SPI_IER_UDRIE;
    SPI4->CR1 = SPI_CR1_SPE;
    preload();
    enable_irq(SPI4_IRQn);
}

void fixture_dac_tick(void)
{
    DAC1->DHR12R2 = instrument_wave(&session->config, phase++);
}

uint8_t fixture_start(struct instrument *s)
{
    const struct instrument_config *c = &s->config;
    session = s;
    cursor = phase = 0U;
    if (c->mode == FD_I2C_MASTER || c->mode == FD_I2C_SENSOR) {
        __HAL_RCC_GPIOF_CLK_ENABLE();
        pins(GPIOF, SDA | SCL, GPIO_MODE_INPUT, 0);
        if ((GPIOF->IDR & (SDA | SCL)) != (SDA | SCL)) return FD_HARDWARE;
    }
    if (c->mode == FD_I2C_MASTER || c->mode == FD_SPI_MASTER)
        half_ticks = 5000U / c->rate;
    switch (c->mode) {
    case FD_I2C_MASTER: return i2c_transfer(c);
    case FD_SPI_MASTER: spi_transfer(c); break;
    case FD_I2C_SENSOR: i2c_sensor(c); break;
    case FD_SPI_SENSOR:
        pins(GPIOE, CS, GPIO_MODE_INPUT, 0);
        if (!(GPIOE->IDR & CS)) return FD_HARDWARE;
        spi_sensor(c->parameter);
        break;
    case FD_DAC:
        pins(GPIOA, GPIO_PIN_5, GPIO_MODE_ANALOG, 0);
        __HAL_RCC_DAC1_CLK_ENABLE();
        DAC1->MCR = DAC_MCR_HFSEL_1;
        fixture_dac_tick();
        DAC1->CR = DAC_CR_EN2;
        break;
    case FD_PWM: {
        __HAL_RCC_TIM1_CLK_ENABLE();
        uint32_t period = (1000000U + c->rate / 2U) / c->rate;
        TIM1->PSC = 249U;
        TIM1->ARR = period - 1U;
        TIM1->CCR1 = (period * c->option + 50U) / 100U;
        TIM1->CCMR1 = TIM_CCMR1_OC1M_1 | TIM_CCMR1_OC1M_2;
        TIM1->EGR = TIM_EGR_UG;
        TIM1->CCER = TIM_CCER_CC1E;
        TIM1->BDTR = TIM_BDTR_MOE;
        TIM1->CR1 = TIM_CR1_CEN;
        pins(GPIOE, GPIO_PIN_9, GPIO_MODE_AF_PP, GPIO_AF1_TIM1);
        break;
    }
    default: return FD_INVALID;
    }
    return FD_OK;
}

void fixture_stop(uint8_t mode)
{
    if (mode == FD_I2C_MASTER || mode == FD_I2C_SENSOR) {
        HAL_NVIC_DisableIRQ(I2C2_EV_IRQn);
        HAL_NVIC_DisableIRQ(I2C2_ER_IRQn);
        HAL_GPIO_DeInit(GPIOF, SDA | SCL);
        __HAL_RCC_I2C2_FORCE_RESET();
        __HAL_RCC_I2C2_RELEASE_RESET();
        __HAL_RCC_I2C2_CLK_DISABLE();
    } else if (mode == FD_SPI_MASTER || mode == FD_SPI_SENSOR) {
        HAL_NVIC_DisableIRQ(SPI4_IRQn);
        HAL_GPIO_DeInit(GPIOE, CS | SCK | MOSI | MISO);
        __HAL_RCC_SPI4_FORCE_RESET();
        __HAL_RCC_SPI4_RELEASE_RESET();
        __HAL_RCC_SPI4_CLK_DISABLE();
    } else if (mode == FD_DAC) {
        __HAL_RCC_DAC1_FORCE_RESET();
        __HAL_RCC_DAC1_RELEASE_RESET();
        __HAL_RCC_DAC1_CLK_DISABLE();
        HAL_GPIO_DeInit(GPIOA, GPIO_PIN_5);
    } else if (mode == FD_PWM) {
        HAL_GPIO_DeInit(GPIOE, GPIO_PIN_9);
        __HAL_RCC_TIM1_FORCE_RESET();
        __HAL_RCC_TIM1_RELEASE_RESET();
        __HAL_RCC_TIM1_CLK_DISABLE();
    }
}
#endif
