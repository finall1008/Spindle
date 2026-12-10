package top.finall.spindle.ui.components

import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridScope
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.aritxonly.teak.common.chrome.TeakChromeDefaults
import com.aritxonly.teak.common.chrome.TeakLargeTitle
import com.aritxonly.teak.common.chrome.TeakPageScaffold
import com.aritxonly.teak.common.chrome.TrackTeakPageScroll
import com.aritxonly.teak.common.chrome.rememberTeakPageScrollState

/** HyperOS 风格页面：大标题随滚动折叠进顶栏，左上玻璃返回键，右上玻璃操作按钮。 */
@Composable
fun ListPage(
    title: String,
    onBack: (() -> Unit)?,
    subtitle: String? = null,
    listState: LazyListState = rememberLazyListState(),
    actions: @Composable RowScope.() -> Unit = {},
    showTitle: Boolean = true,
    backdrop: @Composable () -> Unit = {},
    overlay: @Composable androidx.compose.foundation.layout.BoxScope.() -> Unit = {},
    content: LazyListScope.() -> Unit,
) {
    val pageState = rememberTeakPageScrollState()
    TeakPageScaffold(
        title = title,
        onBack = onBack ?: {},
        showBackButton = onBack != null,
        pageState = pageState,
        topBarActions = actions,
        overlay = overlay,
    ) {
        backdrop()
        TrackTeakPageScroll(listState, pageState)
        LazyColumn(
            state = listState,
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(
                top = WindowInsets.statusBars.asPaddingValues().calculateTopPadding() + TeakChromeDefaults.ContentTopPadding,
                bottom = 190.dp,
            ),
        ) {
            if (showTitle) {
                item(key = "page_title") {
                    TeakLargeTitle(
                        title = title, subtitle = subtitle, pageState = pageState,
                        modifier = Modifier.padding(horizontal = TeakChromeDefaults.ContentHorizontalPadding),
                    )
                }
            }
            content()
        }
    }
}

@Composable
fun GridPage(
    title: String,
    onBack: (() -> Unit)?,
    subtitle: String? = null,
    gridState: LazyGridState = rememberLazyGridState(),
    columns: GridCells = GridCells.Adaptive(150.dp),
    actions: @Composable RowScope.() -> Unit = {},
    content: LazyGridScope.() -> Unit,
) {
    val pageState = rememberTeakPageScrollState()
    TeakPageScaffold(
        title = title,
        onBack = onBack ?: {},
        showBackButton = onBack != null,
        pageState = pageState,
        topBarActions = actions,
    ) {
        TrackTeakPageScroll(gridState, pageState)
        LazyVerticalGrid(
            state = gridState,
            columns = columns,
            modifier = Modifier.fillMaxSize(),
            horizontalArrangement = Arrangement.spacedBy(14.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
            contentPadding = PaddingValues(
                start = 16.dp, end = 16.dp,
                top = WindowInsets.statusBars.asPaddingValues().calculateTopPadding() + TeakChromeDefaults.ContentTopPadding,
                bottom = 190.dp,
            ),
        ) {
            item(key = "page_title", span = { GridItemSpan(maxLineSpan) }) {
                TeakLargeTitle(title = title, subtitle = subtitle, pageState = pageState)
            }
            content()
        }
    }
}
