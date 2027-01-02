package com.graticula.mobile

import android.Manifest
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Notifications
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.clearAndSetSemantics

/** The bell in the bar: how many are unread, and the page of them. The phone's permission is asked for where it stands, once. */
@Composable
fun NewsButton(news: News, open: (Uri) -> Unit) {
    val unread by news.unread.collectAsState()
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { news.start() }
    LaunchedEffect(Unit) { if (news.asks()) { news.asked(); ask.launch(Manifest.permission.POST_NOTIFICATIONS) } }
    IconButton(onClick = { news.page()?.let(open) }) {
        BadgedBox(badge = { if (unread > 0) Badge(containerColor = Bad, contentColor = Color.White, modifier = Modifier.clearAndSetSemantics { }) { Text(if (unread > 99) "99+" else "$unread") } }) {
            Icon(Icons.Outlined.Notifications, if (unread > 0) t("Notifications, {0} unread", unread) else t("Notifications"))
        }
    }
}
