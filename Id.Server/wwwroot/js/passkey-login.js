// Passkey login on the Login page: a button, plus autofill (conditional mediation) in the e-mail field.
// Only one WebAuthn request can be pending in a browser, so every request aborts the one before it:
// without that, the button's get() fails with "A request is already pending" while autofill waits.
// The options are fetched before the click, so the click calls navigator.credentials.get() at once.
// A fetch between the click and get() made the phone (hybrid) login hang on "Connecting with another device".
import { passkeysSupported, fetchOptions, describeError, reportError } from "./passkeys.js"

const form = document.getElementById("passkey-form")
const button = document.getElementById("btnPasskey")
const errorEl = document.getElementById("passkey-error")
const hint = document.querySelector(".passkey-hint")
const rememberMe = document.querySelector('wa-checkbox[name="Input.RememberMe"]')

// The server keeps the challenge for AuthenticatorTimeout. Fetch new options before that.
const optionsMaxAgeMs = 2 * 60 * 1000

/** @type {{ publicKey: PublicKeyCredentialRequestOptions, fetchedAt: number } | null} */
let options = null
let controller = null

function showError(message) {
    errorEl.querySelector(".message").textContent = message
    errorEl.hidden = !message
}

/** Fetch new options. This replaces the challenge on the server, so only the newest options are valid. */
async function loadOptions() {
    const optionsJson = await fetchOptions("PasskeyOptions", form)
    options = { publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(optionsJson), fetchedAt: Date.now() }
}

function optionsAreFresh() {
    return options !== null && Date.now() - options.fetchedAt < optionsMaxAgeMs
}

/** @param {CredentialMediationRequirement | undefined} mediation */
function getCredential(mediation) {
    controller?.abort() // only one request at a time: the button replaces autofill
    controller = new AbortController()
    return navigator.credentials.get({ publicKey: options.publicKey, mediation, signal: controller.signal })
}

function submit(credential) {
    form.elements.credentialJson.value = JSON.stringify(credential)
    form.elements.rememberMe.value = rememberMe?.checked ? "true" : "false"
    form.submit()
}

async function startAutofill() {
    if (!(await PublicKeyCredential.isConditionalMediationAvailable?.())) {
        loadOptions().catch(() => {}) // still fetch the options before the click; the button fetches again if this fails
        return
    }
    try {
        if (!optionsAreFresh())
            await loadOptions()
        if (hint)
            hint.hidden = false
        submit(await getCredential("conditional")) // waits until the user picks a passkey in the e-mail field
    } catch (error) {
        if (error.name !== "AbortError") {
            console.warn("Passkey autofill:", error) // not started by the user, so no message
            reportError(form, error)
        }
    }
}

async function loginWithButton() {
    showError("")
    button.disabled = true
    try {
        if (!optionsAreFresh())
            await loadOptions() // only when the page was open a long time: then the click is not directly followed by get()
        submit(await getCredential(undefined))
    } catch (error) {
        if (error.name !== "AbortError") {
            console.error(error)
            reportError(form, error)
            showError(describeError(error))
        }
        button.disabled = false
        options = null // the challenge may be used up or expired
        startAutofill()
    }
}

if (passkeysSupported && form) {
    button.hidden = false
    button.addEventListener("click", loginWithButton)
    startAutofill()
}
