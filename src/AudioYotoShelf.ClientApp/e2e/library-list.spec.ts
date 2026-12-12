import { expect, test, type Page } from '@playwright/test'
import { mockBackend } from './helpers'

/** Press Tab until the element matching `selector` has focus, as a keyboard-only user would. */
async function tabTo(page: Page, selector: string) {
  await page.locator(selector).first().waitFor()
  for (let i = 0; i < 40; i++) {
    await page.keyboard.press('Tab')
    if (await page.evaluate((sel) => document.activeElement?.matches(sel) ?? false, selector)) {
      return
    }
  }
  throw new Error(`Tab never reached ${selector}`)
}

test.beforeEach(async ({ page }) => {
  await mockBackend(page, { signedIn: true, withBooks: true })
})

test.describe('fresh browser', () => {
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      // Only on the first load: a reload must see what the page stored.
      if (sessionStorage.getItem('seeded')) return
      sessionStorage.setItem('seeded', '1')
      localStorage.removeItem('ays:library:viewMode')
      localStorage.removeItem('ays:library:bookLayout')
    })
  })

  test('a keyboard user switches to List, and the Library reopens in List', async ({ page }) => {
    await page.goto('/library')
    await expect(page.getByTestId('book-card-b1')).toBeVisible()

    await tabTo(page, 'button[aria-label="List view"]')
    await page.keyboard.press('Enter')

    await expect(page.getByRole('button', { name: 'List view' })).toHaveAttribute(
      'aria-pressed',
      'true',
    )
    await expect(page.getByTestId('book-row-b1')).toBeVisible()

    await page.reload()
    await expect(page.getByTestId('book-row-b1')).toBeVisible()
    await expect(page.getByTestId('book-card-b1')).toHaveCount(0)
  })
})

test.describe('List layout', () => {
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      localStorage.removeItem('ays:library:viewMode')
      localStorage.setItem('ays:library:bookLayout', 'list')
    })
  })

  test('a keyboard user can open a book from a row', async ({ page }) => {
    await page.goto('/library')

    await tabTo(page, '[data-testid="book-row-b1"]')
    const outline = await page.evaluate(
      () => getComputedStyle(document.activeElement as HTMLElement).outlineStyle,
    )
    expect(outline).not.toBe('none')
    await page.keyboard.press('Enter')

    await expect(page).toHaveURL(/\/book\/b1$/)
  })

  test('a keyboard user can select rows for a batch transfer', async ({ page }) => {
    await page.goto('/library')
    await tabTo(page, 'button[title="Select multiple books for batch transfer"]')
    await page.keyboard.press('Enter')

    await tabTo(page, '[data-testid="book-row-b1"]')
    await page.keyboard.press('Space')

    await expect(page.getByTestId('book-row-b1')).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByText('1 selected')).toBeVisible()
    await expect(page).toHaveURL(/\/library$/)
  })

  test.describe('on a 375px phone', () => {
    test.use({ viewport: { width: 375, height: 740 } })

    test('rows fit the screen and the title stays readable', async ({ page }) => {
      await page.goto('/library')
      const row = page.getByTestId('book-row-b1')
      await expect(row).toBeVisible()

      const rowBox = await row.boundingBox()
      const title = await row.getByTitle(/The Very Long Title/).boundingBox()
      expect(rowBox!.x + rowBox!.width).toBeLessThanOrEqual(375)
      expect(rowBox!.height).toBeGreaterThanOrEqual(44)
      expect(title!.width).toBeGreaterThan(200)
      expect(title!.x + title!.width).toBeLessThanOrEqual(rowBox!.x + rowBox!.width)

      const fits = await page.evaluate(() => document.body.scrollWidth <= window.innerWidth)
      expect(fits).toBe(true)
    })
  })
})

for (const layout of ['cards', 'list'] as const) {
  test.describe(`batch bar on a 375px phone, ${layout} layout`, () => {
    test.use({ viewport: { width: 375, height: 740 } })

    test.beforeEach(async ({ page }) => {
      await page.addInitScript((l) => {
        localStorage.removeItem('ays:library:viewMode')
        localStorage.setItem('ays:library:bookLayout', l)
      }, layout)
    })

    test('keeps the transfer label on one line with 44px targets', async ({ page }) => {
      await page.goto('/library')
      await page.getByRole('button', { name: 'Select', exact: true }).click()
      await page.getByTestId(layout === 'cards' ? 'book-card-b1' : 'book-row-b1').click()

      const bar = page.getByTestId('batch-bar')
      const transfer = bar.getByRole('button', { name: 'Transfer 1 to Yoto' })
      const cancel = bar.getByRole('button', { name: 'Cancel' })
      await expect(transfer).toBeVisible()
      expect((await transfer.innerText()).trim()).toBe('Transfer 1')

      const barBox = (await bar.boundingBox())!
      const transferBox = (await transfer.boundingBox())!
      const cancelBox = (await cancel.boundingBox())!
      const count = (await bar.getByText('1 selected').boundingBox())!
      expect(barBox.x).toBeGreaterThanOrEqual(0)
      expect(barBox.x + barBox.width).toBeLessThanOrEqual(375)
      expect(transferBox.height).toBeGreaterThanOrEqual(44)
      expect(transferBox.height).toBeLessThan(50)
      expect(cancelBox.height).toBeGreaterThanOrEqual(44)
      expect(count.height).toBeLessThan(25)
    })
  })
}
