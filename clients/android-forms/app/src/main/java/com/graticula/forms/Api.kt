package com.graticula.forms

import com.graticula.mobile.Account

class Api(account: Account) : FormsPortal(account, CLIENT_ID, REDIRECT, AGENT) {
    companion object {
        const val CLIENT_ID = "graticula-forms"
        const val REDIRECT = "graticula-forms://auth/"
        private const val AGENT = "GraticulaForms/" + BuildInfo.VERSION + " Android"
    }
}

object BuildInfo { const val VERSION = "0.1.0" }
