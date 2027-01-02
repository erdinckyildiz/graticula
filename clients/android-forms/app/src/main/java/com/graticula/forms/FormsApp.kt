package com.graticula.forms

import android.app.Application
import com.graticula.mobile.Account
import com.graticula.mobile.HasNews
import com.graticula.mobile.News
import com.graticula.mobile.Words

/** What outlives the screens: the account, the server as the app asks it, and what is new for the person (ADR-400 §5.6). */
class FormsApp : Application(), HasNews {
    lateinit var account: Account
    lateinit var api: Api
    override lateinit var news: News

    override fun onCreate() {
        super.onCreate()
        Words.app = Strings.languages
        account = Account(this)
        api = Api(account)
        news = News(this, account, api)
    }
}
