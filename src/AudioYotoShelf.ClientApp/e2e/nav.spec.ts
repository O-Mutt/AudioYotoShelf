import { expect, test, type Page } from '@playwright/test'
import { mockBackend } from './helpers'

async function signIn(page: Page) {
  await mockBackend(page)
  await page.goto('/')
  await page.locator('input[type="url"]').fill('http://localhost:13378')
  await page.locator('input[type="text"]').first().fill('alice')
  await page.locator('input[type="password"]').fill('password')
  await page.getByRole('button', { name: 'Connect', exact: true }).click()
  await page.getByRole('button', { name: /Continue/ }).click()
  await expect(page).toHaveURL(/\/library/)
}

test.describe('on a 375px phone', () => {
  test.use({ viewport: { width: 375, height: 740 } })

  test('the nav fits and its menu button opens and closes the links', async ({ page }) => {
    await signIn(page)

    const nav = page.getByRole('navigation')
    const fits = await nav.evaluate(
      (el) => el.scrollWidth <= el.clientWidth && document.body.scrollWidth <= window.innerWidth,
    )
    expect(fits).toBe(true)

    const menuButton = page.getByRole('button', { name: 'Menu' })
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeHidden()
    await expect(menuButton).toHaveAttribute('aria-expanded', 'false')

    await menuButton.click()
    await expect(menuButton).toHaveAttribute('aria-expanded', 'true')
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Log out' })).toBeVisible()

    await menuButton.click()
    await expect(page.getByRole('link', { name: 'Transfers' })).toBeHidden()

    await menuButton.click()
    await page.getByRole('link', { name: 'Transfers' }).click()
    await expect(page).toHaveURL(/\/transfers/)
    await expect(menuButton).toHaveAttribute('aria-expanded', 'false')
  })

  test('Escape closes the menu and returns focus to its button', async ({ page }) => {
    await signIn(page)
    const menuButton = page.getByRole('button', { name: 'Menu' })
    expect((await menuButton.boundingBox())?.height).toBeGreaterThanOrEqual(44)

    await menuButton.click()
    const transfers = page.getByRole('link', { name: 'Transfers' })
    expect((await transfers.boundingBox())?.height).toBeGreaterThanOrEqual(44)
    await transfers.focus()
    await page.keyboard.press('Escape')

    await expect(menuButton).toHaveAttribute('aria-expanded', 'false')
    await expect(menuButton).toBeFocused()
  })

  test('Tab through the open menu shows a yoto-blue outline on each stop', async ({ page }) => {
    await signIn(page)
    const menuButton = page.getByRole('button', { name: 'Menu' })
    await menuButton.click()

    const outline = () =>
      page.evaluate(() => {
        const style = getComputedStyle(document.activeElement!)
        return {
          name: document.activeElement!.textContent!.trim(),
          style: style.outlineStyle,
          color: style.outlineColor,
        }
      })
    // #2f74c0, the yoto-blue theme colour.
    const yotoBlue = 'rgb(47, 116, 192)'

    await menuButton.press('Shift+Tab')
    await page.keyboard.press('Tab')
    expect(await outline()).toMatchObject({ style: 'solid', color: yotoBlue })

    const names: string[] = []
    for (let i = 0; i < 4; i++) {
      await page.keyboard.press('Tab')
      const stop = await outline()
      expect(stop).toMatchObject({ style: 'solid', color: yotoBlue })
      names.push(stop.name)
    }
    expect(names).toEqual(['Library', 'Transfers', 'Settings', 'Log out'])
  })

  test('every shared button is at least 44px tall', async ({ page }) => {
    await signIn(page)
    await page.goto('/settings')
    await expect(page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible()

    const heights = await page
      .locator('.btn-primary:visible, .btn-secondary:visible, .btn-danger:visible')
      .evaluateAll((buttons) => buttons.map((b) => b.getBoundingClientRect().height))
    expect(heights.length).toBeGreaterThan(0)
    for (const height of heights) expect(height).toBeGreaterThanOrEqual(44)
  })
})

test('on a desktop the links show without a menu button', async ({ page }) => {
  await signIn(page)

  await expect(page.getByRole('link', { name: 'Transfers' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Settings' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Menu' })).toBeHidden()
})

test('each page has its own title, and a nav link moves focus to its heading', async ({ page }) => {
  await signIn(page)
  await expect(page).toHaveTitle('Library · AudioYotoShelf')

  await page.getByRole('link', { name: 'Transfers' }).click()

  await expect(page).toHaveTitle('Transfers · AudioYotoShelf')
  await expect(page.getByRole('heading', { name: 'Transfers', level: 1 })).toBeFocused()
  await expect(page.getByRole('link', { name: 'Transfers' })).toHaveAttribute(
    'aria-current',
    'page',
  )
})

test('Skip to content is the first tab stop and moves focus to the main content', async ({
  page,
}) => {
  await signIn(page)
  await page.reload()
  await expect(page.getByRole('heading', { name: 'Library', level: 1 })).toBeVisible()

  await page.keyboard.press('Tab')
  const skip = page.getByRole('link', { name: 'Skip to content' })
  await expect(skip).toBeFocused()
  await expect(skip).toBeVisible()
  await page.keyboard.press('Enter')

  await expect(page.getByRole('heading', { name: 'Library', level: 1 })).toBeFocused()
})

test('a focused text field keeps an outline with forced colors on', async ({ page }) => {
  await mockBackend(page)
  await page.emulateMedia({ forcedColors: 'active' })
  await page.goto('/')

  const field = page.locator('input[type="url"]')
  await field.focus()

  const style = await field.evaluate((el) => {
    const s = getComputedStyle(el)
    return { style: s.outlineStyle, width: s.outlineWidth }
  })
  expect(style).toEqual({ style: 'solid', width: '2px' })
})

test('a home screen icon is linked and served as a 180px PNG', async ({ page }) => {
  await mockBackend(page)
  await page.goto('/')

  const href = await page.locator('link[rel="apple-touch-icon"]').getAttribute('href')
  expect(href).toBe('/apple-touch-icon.png')
  const icon = await page.request.get(href!)
  expect(icon.ok()).toBe(true)
  expect(icon.headers()['content-type']).toBe('image/png')
  const png = await icon.body()
  // The IHDR chunk holds the width and height as big-endian 32-bit numbers at bytes 16 and 20.
  expect([png.readUInt32BE(16), png.readUInt32BE(20)]).toEqual([180, 180])
})

test('the browser tab uses the AudioYotoShelf icon and theme colour', async ({ page }) => {
  await mockBackend(page)
  await page.goto('/')

  const href = await page.locator('link[rel="icon"]').getAttribute('href')
  expect(href).toBe('/favicon.svg')
  const icon = await page.request.get(href!)
  expect(icon.ok()).toBe(true)
  expect(await icon.text()).toContain('<svg')
  await expect(page.locator('meta[name="theme-color"]')).toHaveAttribute('content', '#2f74c0')
})
