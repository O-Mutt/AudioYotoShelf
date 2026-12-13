import { describe, expect, it } from 'vitest'
import { yotoSignInErrorFromQuery, yotoSignInErrorText } from '@/utils/yotoSignInError'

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

  it('prefers the sentence for a known code to the description Yoto sent with it', () => {
    expect(yotoSignInErrorText('access_denied', 'The user denied access')).toBe(
      'You cancelled the Yoto sign-in, or Yoto refused it. Try again.',
    )
  })

  it('shows the description for a code it does not know', () => {
    expect(yotoSignInErrorText('consent_required', 'Consent is required')).toBe(
      'Yoto sign-in failed: Consent is required',
    )
  })

  it.each([undefined, null, '', '   '])('shows the code when the description is %j', (detail) => {
    expect(yotoSignInErrorText('consent_required', detail)).toBe(
      'Yoto sign-in failed: consent_required',
    )
  })

  it('has a sentence for the missing_code the server sends when Yoto sent nothing', () => {
    expect(yotoSignInErrorText('missing_code')).toBe('Yoto did not finish the sign-in. Try again.')
  })
})

describe('yotoSignInErrorFromQuery', () => {
  it('reads the code and the detail', () => {
    expect(
      yotoSignInErrorFromQuery({
        yotoError: 'consent_required',
        yotoErrorDetail: 'Consent is required',
      }),
    ).toBe('Yoto sign-in failed: Consent is required')
  })

  it('reads the older form with only yotoError', () => {
    expect(yotoSignInErrorFromQuery({ yotoError: 'The user did not authorize the request' })).toBe(
      'Yoto sign-in failed: The user did not authorize the request',
    )
  })

  it('is null without a yotoError, or with a repeated one', () => {
    expect(yotoSignInErrorFromQuery({})).toBeNull()
    expect(yotoSignInErrorFromQuery({ yotoErrorDetail: 'Consent is required' })).toBeNull()
    expect(yotoSignInErrorFromQuery({ yotoError: ['a', 'b'] })).toBeNull()
  })

  it('ignores a repeated detail and shows the code', () => {
    expect(
      yotoSignInErrorFromQuery({ yotoError: 'consent_required', yotoErrorDetail: ['a', 'b'] }),
    ).toBe('Yoto sign-in failed: consent_required')
  })
})
