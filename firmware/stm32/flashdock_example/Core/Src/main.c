/* USER CODE BEGIN Header */
/**
  ******************************************************************************
  * @file           : main.c
  * @brief          : Main program body
  ******************************************************************************
  * @attention
  *
  * Copyright (c) 2026 STMicroelectronics.
  * All rights reserved.
  *
  * This software is licensed under terms that can be found in the LICENSE file
  * in the root directory of this software component.
  * If no LICENSE file comes with this software, it is provided AS-IS.
  *
  ******************************************************************************
  */
/* USER CODE END Header */
/* Includes ------------------------------------------------------------------*/
#include "main.h"

/* Private includes ----------------------------------------------------------*/
/* USER CODE BEGIN Includes */
#define FLASHDOCK_MINOR 4
#include "instrument_board.h"
#include "../../../../common/bringup.h"
#include "../../../../common/bench.h"
#include <stdio.h>
#include <string.h>
/* USER CODE END Includes */

/* Private typedef -----------------------------------------------------------*/
/* USER CODE BEGIN PTD */

/* USER CODE END PTD */

/* Private define ------------------------------------------------------------*/
/* USER CODE BEGIN PD */

/* USER CODE END PD */

/* Private macro -------------------------------------------------------------*/
/* USER CODE BEGIN PM */

/* USER CODE END PM */

/* Private variables ---------------------------------------------------------*/

COM_InitTypeDef BspCOMInit;

/* USER CODE BEGIN PV */

/* USER CODE END PV */

/* Private function prototypes -----------------------------------------------*/
void SystemClock_Config(void);
static void MX_GPIO_Init(void);
/* USER CODE BEGIN PFP */

/* USER CODE END PFP */

/* Private user code ---------------------------------------------------------*/
/* USER CODE BEGIN 0 */
/* Development board mapping. Neither expansion input has a pull or output driver. */
#define FD_INPUT_A GPIO_PIN_7
#define FD_INPUT_B GPIO_PIN_8

static uint8_t sample_gpio(bool pulse)
{
  if (pulse && BSP_LED_On(LED_RED) != BSP_ERROR_NONE) return 0xFFU;
  uint32_t inputs = GPIOE->IDR;
  return (uint8_t)(((inputs & FD_INPUT_A) ? 1U : 0U) |
                   ((inputs & FD_INPUT_B) ? 2U : 0U) |
                   (BSP_PB_GetState(BUTTON_USER) == GPIO_PIN_SET ? 4U : 0U) |
                   (BSP_LED_GetState(LED_GREEN) == GPIO_PIN_SET ? 8U : 0U) |
                   (BSP_LED_GetState(LED_RED) == GPIO_PIN_SET ? 16U : 0U));
}

static void console_write(const char *text)
{
  if (HAL_UART_Transmit(&hcom_uart[COM1], (const uint8_t *)text,
                        (uint16_t)strlen(text), 100U) != HAL_OK)
  {
    BSP_LED_On(LED_RED);
    Error_Handler();
  }
}
/* USART3 remains the onboard ST-LINK control channel. */
static uint8_t rx_byte;
static volatile uint8_t rx_queue[128], rx_head, rx_tail, rx_fault;
static UART_HandleTypeDef monitor;
static uint32_t monitor_start;
static uint8_t monitor_profile;

void USART3_IRQHandler(void)
{
  HAL_UART_IRQHandler(&hcom_uart[COM1]);
}

void HAL_UART_RxCpltCallback(UART_HandleTypeDef *port)
{
  if (port != &hcom_uart[COM1]) return;
  uint8_t next = (rx_head + 1U) & 127U;
  if (next == rx_tail) rx_fault = 1U;
  else
  {
    rx_queue[rx_head] = rx_byte;
    rx_head = next;
  }
  if (HAL_UART_Receive_IT(port, &rx_byte, 1U) != HAL_OK) rx_fault = 1U;
}

void HAL_UART_ErrorCallback(UART_HandleTypeDef *port)
{
  if (port == &hcom_uart[COM1]) rx_fault = 1U;
}

/* Bench configuration only. No TX enable, no persistence, ten-second lease. */
uint8_t configure_monitor(uint8_t profile)
{
  if (profile == 0xFEU)
  {
    if (!__HAL_RCC_LPUART1_IS_CLK_ENABLED()) return 0U;
    if ((LPUART1->CR1 & (USART_CR1_UE | USART_CR1_TE | USART_CR1_RE)) !=
        (USART_CR1_UE | USART_CR1_RE) || LPUART1->PRESC != UART_PRESCALER_DIV8)
      return 0xFFU;
    uint32_t clock = HAL_RCC_GetPCLK3Freq();
    uint32_t divider = LPUART1->BRR;
    if (divider == UART_DIV_LPUART(clock, 9600U, UART_PRESCALER_DIV8)) return 1U;
    if (divider == UART_DIV_LPUART(clock, 115200U, UART_PRESCALER_DIV8)) return 2U;
    return 0xFFU;
  }
  if (monitor_profile != 0U)
  {
    __HAL_RCC_LPUART1_FORCE_RESET();
    __HAL_RCC_LPUART1_RELEASE_RESET();
    __HAL_RCC_LPUART1_CLK_DISABLE();
    monitor_profile = 0U;
  }
  if (profile == 0U) return 0U;
  __HAL_RCC_LPUART1_CLK_ENABLE();
  monitor_profile = profile;
  monitor = (UART_HandleTypeDef){0};
  monitor.Instance = LPUART1;
  monitor.Init.BaudRate = profile == 1U ? 9600U : 115200U;
  monitor.Init.WordLength = UART_WORDLENGTH_8B;
  monitor.Init.StopBits = UART_STOPBITS_1;
  monitor.Init.Parity = UART_PARITY_NONE;
  monitor.Init.Mode = UART_MODE_RX;
  monitor.Init.HwFlowCtl = UART_HWCONTROL_NONE;
  monitor.Init.OverSampling = UART_OVERSAMPLING_16;
  monitor.Init.ClockPrescaler = UART_PRESCALER_DIV8;
  if (HAL_UART_Init(&monitor) != HAL_OK ||
      configure_monitor(0xFEU) != profile)
  {
    configure_monitor(0U);
    return 0xFFU;
  }
  monitor_start = HAL_GetTick();
  return profile;
}
/* Keep legacy Apply RX from disturbing either capture channel. */
static uint8_t legacy_monitor(uint8_t profile)
{
  return profile != 0xFEU && fd_owns_uart() ? 0xFFU : configure_monitor(profile);
}
/* USER CODE END 0 */

/**
  * @brief  The application entry point.
  * @retval int
  */
int main(void)
{

  /* USER CODE BEGIN 1 */

  /* USER CODE END 1 */

  /* MCU Configuration--------------------------------------------------------*/

  /* Reset of all peripherals, Initializes the Flash interface and the Systick. */
  HAL_Init();

  /* USER CODE BEGIN Init */

  /* USER CODE END Init */

  /* Configure the system clock */
  SystemClock_Config();

  /* USER CODE BEGIN SysInit */

  /* USER CODE END SysInit */

  /* Initialize all configured peripherals */
  MX_GPIO_Init();
  /* USER CODE BEGIN 2 */

  /* USER CODE END 2 */

  /* Initialize leds */
  BSP_LED_Init(LED_GREEN);
  BSP_LED_Init(LED_YELLOW);
  BSP_LED_Init(LED_RED);

  /* Initialize USER push-button, will be used to trigger an interrupt each time it's pressed.*/
  BSP_PB_Init(BUTTON_USER, BUTTON_MODE_EXTI);

  /* Initialize COM1 port (115200, 8 bits (7-bit data + 1 stop bit), no parity */
  BspCOMInit.BaudRate   = 115200;
  BspCOMInit.WordLength = COM_WORDLENGTH_8B;
  BspCOMInit.StopBits   = COM_STOPBITS_1;
  BspCOMInit.Parity     = COM_PARITY_NONE;
  BspCOMInit.HwFlowCtl  = COM_HWCONTROL_NONE;
  if (BSP_COM_Init(COM1, &BspCOMInit) != BSP_ERROR_NONE)
  {
    Error_Handler();
  }

  /* Infinite loop */
  /* USER CODE BEGIN WHILE */
  struct bench_parser parser = {.gpio = sample_gpio, .instrument = fd_command};
  uint8_t reply[BENCH_SIZE];
  HAL_GPIO_DeInit(ARD_D1_TX_GPIO_Port, ARD_D1_TX_Pin);
  HAL_NVIC_SetPriority(USART3_IRQn, 5U, 0U);
  HAL_NVIC_EnableIRQ(USART3_IRQn);
  if (HAL_UART_Receive_IT(&hcom_uart[COM1], &rx_byte, 1U) != HAL_OK) Error_Handler();
  struct button_filter button = {0};
  unsigned long sequence = 0;
  uint32_t last_ms = HAL_GetTick() - 1000U;
#if FD_FIXTURE_OUTPUTS
  console_write("FlashDock NUCLEO-H563ZI v" FLASHDOCK_VERSION " FIXTURE OUTPUTS READY\r\n");
#else
  console_write("FlashDock NUCLEO-H563ZI v" FLASHDOCK_VERSION " READY\r\n");
#endif
  while (1)
  {
    uint32_t now = HAL_GetTick();
    if (bench_pulse_expired(&parser, now)) BSP_LED_Off(LED_RED);
    if (button_pressed(&button, BSP_PB_GetState(BUTTON_USER) == GPIO_PIN_SET, now))
    {
      BSP_LED_Toggle(LED_YELLOW);
      console_write("Button pressed\r\n");
    }

    if ((uint32_t)(now - last_ms) >= 1000U)
    {
      char line[40];
      last_ms += 1000U;
      BSP_LED_On(LED_GREEN);
      int length = snprintf(line, sizeof(line), "Heartbeat: %lu\r\n", sequence++);
      if (length <= 0 || (size_t)length >= sizeof(line))
      {
        Error_Handler();
      }
      console_write(line);
    }
    else if ((uint32_t)(now - last_ms) >= 500U)
    {
      BSP_LED_Off(LED_GREEN);
    }
    fd_service(now);
    if (!fd_owns_uart() && monitor_profile && (uint32_t)(now - monitor_start) >= 10000U) configure_monitor(0U);
    /* Discard partial data if a debugger or an overrun disrupted console RX. */
    if (rx_fault || !NVIC_GetEnableIRQ(USART3_IRQn) ||
        __HAL_UART_GET_FLAG(&hcom_uart[COM1], UART_FLAG_ORE))
    {
      HAL_NVIC_DisableIRQ(USART3_IRQn);
      HAL_UART_AbortReceive(&hcom_uart[COM1]);
      __HAL_UART_CLEAR_OREFLAG(&hcom_uart[COM1]);
      __HAL_UART_SEND_REQ(&hcom_uart[COM1], UART_RXDATA_FLUSH_REQUEST);
      bench_rx_reset(&parser);
      rx_tail = rx_head;
      rx_fault = 0U;
      if (HAL_UART_Receive_IT(&hcom_uart[COM1], &rx_byte, 1U) != HAL_OK) Error_Handler();
      HAL_NVIC_EnableIRQ(USART3_IRQn);
    }
    for (uint8_t i = 0; i < 64U && rx_tail != rx_head && !rx_fault; ++i)
    {
      uint8_t value = rx_queue[rx_tail];
      rx_tail = (rx_tail + 1U) & 127U;
      uint8_t size = bench_push(&parser, value, now, 1U, legacy_monitor, reply);
      if (size && HAL_UART_Transmit(&hcom_uart[COM1], reply, size, 100U) != HAL_OK) Error_Handler();
    }
    HAL_Delay(1U);

    /* USER CODE END WHILE */

    /* USER CODE BEGIN 3 */
  }
  /* USER CODE END 3 */
}

/**
  * @brief System Clock Configuration
  * @retval None
  */
void SystemClock_Config(void)
{
  RCC_OscInitTypeDef RCC_OscInitStruct = {0};
  RCC_ClkInitTypeDef RCC_ClkInitStruct = {0};

  /** Configure the main internal regulator output voltage
  */
  __HAL_PWR_VOLTAGESCALING_CONFIG(PWR_REGULATOR_VOLTAGE_SCALE0);

  while(!__HAL_PWR_GET_FLAG(PWR_FLAG_VOSRDY)) {}

  /** Initializes the RCC Oscillators according to the specified parameters
  * in the RCC_OscInitTypeDef structure.
  */
  RCC_OscInitStruct.OscillatorType = RCC_OSCILLATORTYPE_HSE;
  RCC_OscInitStruct.HSEState = RCC_HSE_BYPASS;
  RCC_OscInitStruct.PLL.PLLState = RCC_PLL_ON;
  RCC_OscInitStruct.PLL.PLLSource = RCC_PLL1_SOURCE_HSE;
  RCC_OscInitStruct.PLL.PLLM = 4;
  RCC_OscInitStruct.PLL.PLLN = 250;
  RCC_OscInitStruct.PLL.PLLP = 2;
  RCC_OscInitStruct.PLL.PLLQ = 2;
  RCC_OscInitStruct.PLL.PLLR = 2;
  RCC_OscInitStruct.PLL.PLLRGE = RCC_PLL1_VCIRANGE_1;
  RCC_OscInitStruct.PLL.PLLVCOSEL = RCC_PLL1_VCORANGE_WIDE;
  RCC_OscInitStruct.PLL.PLLFRACN = 0;
  if (HAL_RCC_OscConfig(&RCC_OscInitStruct) != HAL_OK)
  {
    Error_Handler();
  }

  /** Initializes the CPU, AHB and APB buses clocks
  */
  RCC_ClkInitStruct.ClockType = RCC_CLOCKTYPE_HCLK|RCC_CLOCKTYPE_SYSCLK
                              |RCC_CLOCKTYPE_PCLK1|RCC_CLOCKTYPE_PCLK2
                              |RCC_CLOCKTYPE_PCLK3;
  RCC_ClkInitStruct.SYSCLKSource = RCC_SYSCLKSOURCE_PLLCLK;
  RCC_ClkInitStruct.AHBCLKDivider = RCC_SYSCLK_DIV1;
  RCC_ClkInitStruct.APB1CLKDivider = RCC_HCLK_DIV1;
  RCC_ClkInitStruct.APB2CLKDivider = RCC_HCLK_DIV1;
  RCC_ClkInitStruct.APB3CLKDivider = RCC_HCLK_DIV1;

  if (HAL_RCC_ClockConfig(&RCC_ClkInitStruct, FLASH_LATENCY_5) != HAL_OK)
  {
    Error_Handler();
  }

  /** Configure the programming delay
  */
  __HAL_FLASH_SET_PROGRAM_DELAY(FLASH_PROGRAMMING_DELAY_2);
}

/**
  * @brief GPIO Initialization Function
  * @param None
  * @retval None
  */
static void MX_GPIO_Init(void)
{
  GPIO_InitTypeDef GPIO_InitStruct = {0};
  /* USER CODE BEGIN MX_GPIO_Init_1 */

  /* USER CODE END MX_GPIO_Init_1 */

  /* GPIO Ports Clock Enable */
  __HAL_RCC_GPIOE_CLK_ENABLE();
  __HAL_RCC_GPIOC_CLK_ENABLE();
  __HAL_RCC_GPIOH_CLK_ENABLE();
  __HAL_RCC_GPIOA_CLK_ENABLE();
  __HAL_RCC_GPIOB_CLK_ENABLE();
  __HAL_RCC_GPIOG_CLK_ENABLE();

  /*Configure GPIO pins : RMII_MDC_Pin RMII_RXD0_Pin RMII_RXD1_Pin */
  GPIO_InitStruct.Pin = RMII_MDC_Pin|RMII_RXD0_Pin|RMII_RXD1_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_HIGH;
  GPIO_InitStruct.Alternate = GPIO_AF11_ETH;
  HAL_GPIO_Init(GPIOC, &GPIO_InitStruct);

  /*Configure GPIO pins : RMII_REF_CLK_Pin RMII_MDIO_Pin RMII_CRS_DV_Pin */
  GPIO_InitStruct.Pin = RMII_REF_CLK_Pin|RMII_MDIO_Pin|RMII_CRS_DV_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_HIGH;
  GPIO_InitStruct.Alternate = GPIO_AF11_ETH;
  HAL_GPIO_Init(GPIOA, &GPIO_InitStruct);

  /*Configure GPIO pin : VBUS_SENSE_Pin */
  GPIO_InitStruct.Pin = VBUS_SENSE_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_ANALOG;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  HAL_GPIO_Init(VBUS_SENSE_GPIO_Port, &GPIO_InitStruct);

  /*Configure GPIO pins : UCPD_CC1_Pin UCPD_CC2_Pin */
  GPIO_InitStruct.Pin = UCPD_CC1_Pin|UCPD_CC2_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_ANALOG;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  HAL_GPIO_Init(GPIOB, &GPIO_InitStruct);

  /*Configure GPIO pin : RMII_TXD1_Pin */
  GPIO_InitStruct.Pin = RMII_TXD1_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_HIGH;
  GPIO_InitStruct.Alternate = GPIO_AF11_ETH;
  HAL_GPIO_Init(RMII_TXD1_GPIO_Port, &GPIO_InitStruct);

  /*Configure GPIO pin : UCPD_FLT_Pin */
  GPIO_InitStruct.Pin = UCPD_FLT_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_IT_RISING;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  HAL_GPIO_Init(UCPD_FLT_GPIO_Port, &GPIO_InitStruct);

  /*Configure GPIO pins : USB_FS_N_Pin USB_FS_P_Pin */
  GPIO_InitStruct.Pin = USB_FS_N_Pin|USB_FS_P_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_LOW;
  GPIO_InitStruct.Alternate = GPIO_AF10_USB;
  HAL_GPIO_Init(GPIOA, &GPIO_InitStruct);

  /*Configure GPIO pins : SWDIO_Pin T_JTDI_Pin */
  GPIO_InitStruct.Pin = SWDIO_Pin|T_JTDI_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_PULLUP;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_LOW;
  GPIO_InitStruct.Alternate = GPIO_AF0_TRACE;
  HAL_GPIO_Init(GPIOA, &GPIO_InitStruct);

  /*Configure GPIO pins : RMII_TXT_EN_Pin RMI_TXD0_Pin */
  GPIO_InitStruct.Pin = RMII_TXT_EN_Pin|RMI_TXD0_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_HIGH;
  GPIO_InitStruct.Alternate = GPIO_AF11_ETH;
  HAL_GPIO_Init(GPIOG, &GPIO_InitStruct);

  /*Configure GPIO pin : SWO_Pin */
  GPIO_InitStruct.Pin = SWO_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_LOW;
  GPIO_InitStruct.Alternate = GPIO_AF0_TRACE;
  HAL_GPIO_Init(SWO_GPIO_Port, &GPIO_InitStruct);

  /*Configure GPIO pins : ARD_D1_TX_Pin ARD_D0_RX_Pin */
  GPIO_InitStruct.Pin = ARD_D1_TX_Pin|ARD_D0_RX_Pin;
  GPIO_InitStruct.Mode = GPIO_MODE_AF_PP;
  GPIO_InitStruct.Pull = GPIO_NOPULL;
  GPIO_InitStruct.Speed = GPIO_SPEED_FREQ_LOW;
  GPIO_InitStruct.Alternate = GPIO_AF8_LPUART1;
  HAL_GPIO_Init(GPIOB, &GPIO_InitStruct);

  /* USER CODE BEGIN MX_GPIO_Init_2 */
  GPIO_InitTypeDef inputs = {0};
  inputs.Pin = FD_INPUT_A | FD_INPUT_B;
  inputs.Mode = GPIO_MODE_INPUT;
  inputs.Pull = GPIO_NOPULL;
  HAL_GPIO_Init(GPIOE, &inputs);

  /* USER CODE END MX_GPIO_Init_2 */
}

/* USER CODE BEGIN 4 */

/* USER CODE END 4 */

/**
  * @brief  This function is executed in case of error occurrence.
  * @param None
  * @retval None
  */
void Error_Handler(void)
{
  /* USER CODE BEGIN Error_Handler_Debug */
  /* User can add his own implementation to report the HAL error return state */
  __disable_irq();
  fd_stop();
  while (1)
  {
  }
  /* USER CODE END Error_Handler_Debug */
}
#ifdef USE_FULL_ASSERT
/**
  * @brief  Reports the name of the source file and the source line number
  *         where the assert_param error has occurred.
  * @param  file: pointer to the source file name
  * @param  line: assert_param error line source number
  * @retval None
  */
void assert_failed(uint8_t *file, uint32_t line)
{
  /* USER CODE BEGIN 6 */
  /* User can add his own implementation to report the file name and line number,
     ex: printf("Wrong parameters value: file %s on line %d\r\n", file, line) */
  /* USER CODE END 6 */
}
#endif /* USE_FULL_ASSERT */
