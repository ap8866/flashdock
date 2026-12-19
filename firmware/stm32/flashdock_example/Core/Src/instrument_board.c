#include "main.h"
#include "instrument_board.h"

static struct instrument capture;
static UART_HandleTypeDef uart_b;

bool fd_owns_uart(void)
{
    return capture.running && capture.config.mode <= FD_UART_AB;
}

static void uart_event(USART_TypeDef *uart, uint8_t key)
{
    uint32_t tick = TIM2->CNT;
    uint32_t flags = uart->ISR;
    uint32_t errors = flags & (USART_ISR_ORE | USART_ISR_FE | USART_ISR_NE | USART_ISR_PE);
    if (errors) {
        uart->ICR = errors;
        instrument_put(&capture, tick, key | 0x80U, (uint8_t)errors);
    }
    if (flags & USART_ISR_RXNE_RXFNE) {
        uint8_t value = (uint8_t)uart->RDR;
        if (!(errors & (USART_ISR_FE | USART_ISR_NE | USART_ISR_PE)))
            instrument_put(&capture, tick, key, value);
    }
}

void LPUART1_IRQHandler(void) { uart_event(LPUART1, 1U); }
void UART4_IRQHandler(void) { uart_event(UART4, 2U); }

static void listen(USART_TypeDef *uart, IRQn_Type irq)
{
    uart->CR3 |= USART_CR3_EIE;
    uart->CR1 |= USART_CR1_RXNEIE_RXFNEIE;
    HAL_NVIC_ClearPendingIRQ(irq);
    HAL_NVIC_SetPriority(irq, 6U, 0U);
    HAL_NVIC_EnableIRQ(irq);
}

static uint8_t start_uart(const struct instrument_config *c)
{
    if (c->mode != FD_UART_B) {
        if (configure_monitor(c->parameter) != c->parameter) return FD_HARDWARE;
        listen(LPUART1, LPUART1_IRQn);
    }
    if (c->mode != FD_UART_A) {
        __HAL_RCC_UART4_CLK_ENABLE();
        GPIO_InitTypeDef input = {.Pin = GPIO_PIN_11, .Mode = GPIO_MODE_AF_PP,
                                  .Alternate = GPIO_AF8_UART4, .Pull = GPIO_NOPULL};
        HAL_GPIO_Init(GPIOC, &input);
        uart_b = (UART_HandleTypeDef){.Instance = UART4};
        uart_b.Init.BaudRate = c->option == 1U ? 9600U : 115200U;
        uart_b.Init.Mode = UART_MODE_RX;
        uart_b.Init.WordLength = UART_WORDLENGTH_8B;
        uart_b.Init.ClockPrescaler = UART_PRESCALER_DIV8;
        if (HAL_UART_Init(&uart_b) != HAL_OK) return FD_HARDWARE;
        listen(UART4, UART4_IRQn);
    }
    return FD_OK;
}

/* One 20 ms polled burst, with interrupts left enabled. The tick resolution
 * does not imply a guaranteed sampling rate. Keep only changes. */
static void trace(bool spi)
{
    GPIO_InitTypeDef input = {.Mode = GPIO_MODE_INPUT, .Pull = GPIO_NOPULL};
    __HAL_RCC_GPIOF_CLK_ENABLE();
    input.Pin = spi ? 0x7800U : 3U;
    HAL_GPIO_Init(spi ? GPIOE : GPIOF, &input);
    uint8_t previous = 0xFFU;
    uint32_t start = TIM2->CNT;
    do {
        uint32_t tick = TIM2->CNT;
        uint8_t state = spi ? (uint8_t)((GPIOE->IDR >> 11) & 15U) : (uint8_t)(GPIOF->IDR & 3U);
        if (state != previous) {
            instrument_put(&capture, tick, 0U, state);
            previous = state;
            if (capture.dropped) break;
        }
    } while ((uint32_t)(TIM2->CNT - start) < 200000U);
}

static uint8_t adc_start(void)
{
    GPIO_InitTypeDef input = {.Pin = GPIO_PIN_0, .Mode = GPIO_MODE_ANALOG};
    HAL_GPIO_Init(GPIOC, &input);
    __HAL_RCC_ADC_CLK_ENABLE();
    __HAL_RCC_ADCDAC_CONFIG(RCC_ADCDACCLKSOURCE_HCLK);
    ADC12_COMMON->CCR = 7UL << ADC_CCR_PRESC_Pos; /* asynchronous /16 */
    ADC1->CR = ADC_CR_ADVREGEN;
    HAL_Delay(1U);
    ADC1->CR |= ADC_CR_ADCAL;
    uint32_t then = HAL_GetTick();
    while (ADC1->CR & ADC_CR_ADCAL)
        if ((uint32_t)(HAL_GetTick() - then) >= 5U) return FD_TIMEOUT;
    HAL_Delay(1U);
    ADC1->SMPR2 = ADC_SMPR2_SMP10;
    ADC1->SQR1 = 10UL << ADC_SQR1_SQ1_Pos;
    ADC1->CR |= ADC_CR_ADEN;
    then = HAL_GetTick();
    while (!(ADC1->ISR & ADC_ISR_ADRDY))
        if ((uint32_t)(HAL_GetTick() - then) >= 5U) return FD_TIMEOUT;
    return FD_OK;
}

void TIM6_IRQHandler(void)
{
    TIM6->SR = 0;
    if (!capture.running) return;
    if (capture.config.mode == FD_ADC) {
        uint32_t tick = TIM2->CNT;
        if (ADC1->ISR & ADC_ISR_EOC) {
            uint16_t code = (uint16_t)ADC1->DR;
            instrument_put(&capture, tick, (uint8_t)(code >> 8), (uint8_t)code);
        } else ++capture.dropped;
        ADC1->CR |= ADC_CR_ADSTART;
    }
#if FD_FIXTURE_OUTPUTS
    else if (capture.config.mode == FD_DAC) fixture_dac_tick();
#endif
}

static void sample_timer(uint32_t rate)
{
    __HAL_RCC_TIM6_CLK_ENABLE();
    uint32_t base = rate < 16U ? 10000U : 1000000U;
    TIM6->PSC = 250000000U / base - 1U;
    TIM6->ARR = (base + rate / 2U) / rate - 1U;
    TIM6->EGR = TIM_EGR_UG;
    TIM6->SR = 0;
    TIM6->DIER = TIM_DIER_UIE;
    HAL_NVIC_ClearPendingIRQ(TIM6_IRQn);
    HAL_NVIC_SetPriority(TIM6_IRQn, 6U, 0U);
    HAL_NVIC_EnableIRQ(TIM6_IRQn);
    TIM6->CR1 = TIM_CR1_CEN;
}

void fd_stop(void)
{
    if (!capture.running) return;
    uint8_t mode = capture.config.mode;
    if (mode <= FD_UART_AB) {
        HAL_NVIC_DisableIRQ(LPUART1_IRQn);
        HAL_NVIC_DisableIRQ(UART4_IRQn);
        if (mode != FD_UART_B) configure_monitor(0U);
        if (mode != FD_UART_A) {
            __HAL_RCC_UART4_FORCE_RESET();
            __HAL_RCC_UART4_RELEASE_RESET();
            __HAL_RCC_UART4_CLK_DISABLE();
            HAL_GPIO_DeInit(GPIOC, GPIO_PIN_11);
        }
    }
    if (mode == FD_ADC || mode == FD_DAC) {
        HAL_NVIC_DisableIRQ(TIM6_IRQn);
        __HAL_RCC_TIM6_FORCE_RESET();
        __HAL_RCC_TIM6_RELEASE_RESET();
        __HAL_RCC_TIM6_CLK_DISABLE();
    }
    if (mode == FD_ADC) {
        __HAL_RCC_ADC_FORCE_RESET();
        __HAL_RCC_ADC_RELEASE_RESET();
        __HAL_RCC_ADC_CLK_DISABLE();
        HAL_GPIO_DeInit(GPIOC, GPIO_PIN_0);
    }
    if (mode == FD_I2C_TRACE) HAL_GPIO_DeInit(GPIOF, 3U);
    if (mode == FD_SPI_TRACE) HAL_GPIO_DeInit(GPIOE, 0x7800U);
#if FD_FIXTURE_OUTPUTS
    if (mode >= FD_I2C_MASTER) fixture_stop(mode);
#endif
    TIM2->CR1 = 0;
    __HAL_RCC_TIM2_CLK_DISABLE();
    capture.running = false;
}

void fd_service(uint32_t now)
{
    if (capture.fault || instrument_expired(&capture, now)) fd_stop();
}

static uint8_t start(const struct instrument_config *c)
{
    uint8_t gate = instrument_authorize(c->mode, capture.running || configure_monitor(0xFEU) != 0U,
                                        FD_FIXTURE_OUTPUTS, BSP_PB_GetState(BUTTON_USER) == GPIO_PIN_SET);
    if (gate != FD_OK) return gate;
    if (HAL_RCC_GetPCLK1Freq() != 250000000U || HAL_RCC_GetPCLK2Freq() != 250000000U)
        return FD_HARDWARE;
    capture.config = *c;
    capture.head = capture.tail = capture.dropped = 0U;
    capture.fault = FD_OK;
    capture.started = HAL_GetTick();
    __HAL_RCC_TIM2_CLK_ENABLE();
    TIM2->PSC = 24U;
    TIM2->ARR = UINT32_MAX;
    TIM2->EGR = TIM_EGR_UG;
    TIM2->CR1 = TIM_CR1_CEN;
    capture.running = true;
    uint8_t result = FD_OK;
    if (c->mode <= FD_UART_AB) result = start_uart(c);
    else if (c->mode <= FD_SPI_TRACE) {
        trace(c->mode == FD_SPI_TRACE);
        fd_stop();
    } else if (c->mode == FD_ADC) {
        result = adc_start();
        if (result == FD_OK) {
            ADC1->CR |= ADC_CR_ADSTART;
            sample_timer(c->rate);
        }
    }
#if FD_FIXTURE_OUTPUTS
    else {
        result = fixture_start(&capture);
        if (result == FD_OK && c->mode == FD_DAC && c->parameter)
            sample_timer(32U * c->rate);
        if (c->mode == FD_I2C_MASTER || c->mode == FD_SPI_MASTER) fd_stop();
    }
#endif
    if (result != FD_OK) {
        capture.fault = result;
        fd_stop();
    }
    return result;
}

uint8_t fd_command(const uint8_t *input, uint8_t length, uint8_t *out)
{
    struct instrument_config config;
    uint8_t error = FD_OK;
    if (input[0] == 1U) {
        error = instrument_decode(&config, input, length) ? start(&config) : FD_INVALID;
    } else if (length != 1U || input[0] > 3U) error = FD_INVALID;
    else if (input[0] == 3U) fd_stop();
    uint8_t n = instrument_page(&capture, out, error == FD_OK && input[0] == 2U, FD_FIXTURE_OUTPUTS);
    if (error) out[0] = error;
    return n;
}
