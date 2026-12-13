import type { LocationQuery } from 'vue-router'

// The server sends Yoto's OAuth error code as ?yotoError= and Yoto's error_description, when there
// is one, as ?yotoErrorDetail= (AuthController.YotoCallback). A code such as "access_denied" means
// nothing to the person, so the standard codes (RFC 6749, section 4.1.2.1) get a plain sentence.
// A Map, not an object, so a value typed into the address bar cannot land on an inherited property.
const MESSAGES = new Map([
  ['access_denied', 'You cancelled the Yoto sign-in, or Yoto refused it. Try again.'],
  ['server_error', 'Yoto had a problem with the sign-in. Try again.'],
  ['temporarily_unavailable', 'Yoto sign-in is not available right now. Try again later.'],
  ['invalid_request', 'Yoto did not accept the sign-in request. Try again.'],
  ['invalid_scope', 'Yoto did not accept the sign-in request. Try again.'],
  ['unsupported_response_type', 'Yoto did not accept the sign-in request. Try again.'],
  [
    'unauthorized_client',
    'Yoto does not allow this app to sign in. Ask your admin to check the Yoto settings.',
  ],
  // Not an OAuth code: the server sends it when Yoto came back with neither a code nor an error.
  ['missing_code', 'Yoto did not finish the sign-in. Try again.'],
])

/**
 * The text to show for a refused Yoto sign-in: a sentence for a known code, else Yoto's own
 * description, else the code. An older redirect sent only the description as `yotoError`; with no
 * detail it falls through to the last case and shows as before.
 */
export function yotoSignInErrorText(code: string, detail?: string | null): string {
  const known = MESSAGES.get(code.trim())
  if (known) return known
  return `Yoto sign-in failed: ${detail?.trim() ? detail : code}`
}

/** The text for the `?yotoError=` and `?yotoErrorDetail=` a page was opened with, or null. */
export function yotoSignInErrorFromQuery(query: LocationQuery): string | null {
  const { yotoError: code, yotoErrorDetail: detail } = query
  if (typeof code !== 'string') return null
  return yotoSignInErrorText(code, typeof detail === 'string' ? detail : null)
}
