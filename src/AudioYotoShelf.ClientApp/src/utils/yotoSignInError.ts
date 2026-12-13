// The server passes on Yoto's error_description, or the bare OAuth error code when Yoto sends none
// (AuthController.YotoCallback). A code such as "access_denied" means nothing to the person, so the
// standard codes (RFC 6749, section 4.1.2.1) get a plain sentence. A Map, not an object, so a value
// typed into the address bar cannot land on an inherited property.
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
])

/** The text to show for the `?yotoError=` value Yoto's sign-in sent the browser back with. */
export function yotoSignInErrorText(returned: string): string {
  return MESSAGES.get(returned.trim()) ?? `Yoto sign-in failed: ${returned}`
}
