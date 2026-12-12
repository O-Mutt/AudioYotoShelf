import { isAxiosError } from 'axios'
import type { YotoRefusalCode } from '@/types'

/** Extract a human-readable message from an unknown caught error (axios or otherwise). */
export function errorMessage(err: unknown, fallback = 'Something went wrong'): string {
  if (isAxiosError(err)) return err.response?.data?.message ?? err.message
  if (err instanceof Error) return err.message
  return fallback
}

/**
 * The server's message when it refused a book for being over the Yoto card limits: a 409 whose body
 * carries `capacity`. Null for any other error, including other 409s.
 */
export function capacityRefusalMessage(err: unknown): string | null {
  if (!isAxiosError(err) || err.response?.status !== 409 || !err.response.data?.capacity)
    return null
  return errorMessage(err)
}

/** HTTP status code from an axios error, or undefined for non-HTTP failures. */
export function statusCode(err: unknown): number | undefined {
  return isAxiosError(err) ? err.response?.status : undefined
}

const YOTO_REFUSAL_CODES: readonly string[] = ['yoto_not_connected', 'yoto_session_expired']

/**
 * Why the server refused a Yoto call: a 403 whose body carries one of the Yoto codes. Null for any
 * other error. Not a 401, which the app keeps for its own session ending.
 */
export function yotoRefusal(err: unknown): YotoRefusalCode | null {
  if (!isAxiosError(err) || err.response?.status !== 403) return null
  const code: unknown = err.response.data?.code
  return typeof code === 'string' && YOTO_REFUSAL_CODES.includes(code)
    ? (code as YotoRefusalCode)
    : null
}
