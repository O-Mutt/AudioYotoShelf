import { describe, expect, it } from 'vitest'
import { yotoSignInErrorText } from '@/utils/yotoSignInError'

describe('yotoSignInErrorText', () => {
  it('turns access_denied into a plain sentence', () => {
    expect(yotoSignInErrorText('access_denied')).toBe(
      'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
    )
  })

  it.each([
    'server_error',
    'temporarily_unavailable',
    'invalid_request',
    'invalid_scope',
    'unsupported_response_type',
    'unauthorized_client',
  ])('gives %s a sentence without the code in it', (code) => {
    const text = yotoSignInErrorText(code)
    expect(text).not.toContain(code)
    expect(text).toMatch(/^Yoto .*\.$/)
  })

  it('shows any other text as Yoto sent it', () => {
    expect(yotoSignInErrorText('The user did not authorize the request')).toBe(
      'Yoto sign-in failed: The user did not authorize the request',
    )
  })

  it('does not treat an inherited property name as a known code', () => {
    expect(yotoSignInErrorText('constructor')).toBe('Yoto sign-in failed: constructor')
  })
})
