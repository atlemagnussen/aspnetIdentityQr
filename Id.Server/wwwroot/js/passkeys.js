// Shared by the login page and Manage/Passkeys. Options come from a Razor page handler, which checks the antiforgery token.

export const passkeysSupported =
    typeof window.PublicKeyCredential !== "undefined" &&
    typeof PublicKeyCredential.parseCreationOptionsFromJSON === "function" &&
    typeof PublicKeyCredential.parseRequestOptionsFromJSON === "function"

/**
 * POST to a handler of the current page and return its JSON.
 * @param {string} handler - page handler name, e.g. "PasskeyOptions"
 * @param {HTMLFormElement} form - a form with the antiforgery token
 * @param {AbortSignal} [signal]
 */
export async function fetchOptions(handler, form, signal) {
    const body = new FormData()
    const token = form.querySelector("input[name=__RequestVerificationToken]")
    if (token)
        body.append(token.name, token.value)

    const response = await fetch(`${location.pathname}?handler=${encodeURIComponent(handler)}`, {
        method: "POST",
        body,
        credentials: "same-origin",
        signal,
    })
    if (!response.ok)
        throw new Error(`The server answered ${response.status}. Reload the page and try again.`)
    return response.json()
}

/**
 * Send a browser error to the page's PasskeyError handler, so it is in the server logs. Never throws.
 * @param {HTMLFormElement} form - a form with the antiforgery token
 * @param {Error} error
 */
export function reportError(form, error) {
    const body = new FormData()
    const token = form.querySelector("input[name=__RequestVerificationToken]")
    if (token)
        body.append(token.name, token.value)
    body.append("name", error?.name ?? "")
    body.append("message", error?.message ?? String(error))

    fetch(`${location.pathname}?handler=PasskeyError`, { method: "POST", body, credentials: "same-origin" })
        .catch(() => {}) // logging must not break the page
}

/** @param {Error} error */
export function describeError(error) {
    switch (error.name) {
        case "NotAllowedError":
            return "No passkey was used. The request was cancelled or timed out."
        case "InvalidStateError":
            return "This device already has a passkey for your account."
        case "SecurityError":
            return "Passkeys do not work on this address."
        default:
            return error.message
    }
}
