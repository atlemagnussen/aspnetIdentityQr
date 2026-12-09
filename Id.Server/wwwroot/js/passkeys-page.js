import { passkeysSupported, fetchOptions, describeError, reportError } from "./passkeys.js"

const createForm = document.getElementById("create-passkey-form")
const addButton = document.getElementById("add-passkey")
const errorEl = document.getElementById("passkey-error")

function showError(message) {
    errorEl.querySelector(".message").textContent = message
    errorEl.hidden = !message
}

async function addPasskey() {
    showError("")
    addButton.disabled = true
    try {
        const optionsJson = await fetchOptions("CreationOptions", createForm)
        const publicKey = PublicKeyCredential.parseCreationOptionsFromJSON(optionsJson)
        const credential = await navigator.credentials.create({ publicKey })
        createForm.elements.credentialJson.value = JSON.stringify(credential)
        createForm.submit() // the server verifies and stores it, then reloads the list
    } catch (error) {
        console.error(error)
        reportError(createForm, error)
        showError(describeError(error))
        addButton.disabled = false
    }
}

if (passkeysSupported) {
    addButton.addEventListener("click", addPasskey)
} else {
    document.getElementById("passkeys-unsupported").hidden = false
    addButton.disabled = true
}

const renameDialog = document.getElementById("rename-passkey")
const renameForm = document.getElementById("rename-passkey-form")
for (const button of document.querySelectorAll("button.rename-passkey")) {
    button.addEventListener("click", () => {
        renameForm.elements.credentialId.value = button.dataset.credentialId
        renameForm.elements.name.value = button.dataset.name ?? ""
        renameDialog.open = true
    })
}
renameDialog.addEventListener("wa-after-show", () => renameForm.elements.name.select())

for (const form of document.querySelectorAll("form[data-confirm]")) {
    form.addEventListener("submit", event => {
        if (!confirm(form.dataset.confirm))
            event.preventDefault()
    })
}
