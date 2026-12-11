package io.github.feluminais.reelcabin.ui.library

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import coil3.ImageLoader
import coil3.compose.AsyncImage
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.Poster
import io.github.feluminais.reelcabin.library.TitlePerson

/** A person's photo in a circle, over the first letters of their name, which show when there is no photo. */
@Composable
internal fun PersonPhoto(name: String, path: String?, images: ImageLoader, size: Dp, modifier: Modifier = Modifier) {
    val photo = remember(path) { Poster.of(path, Poster.PERSON_WIDTH) }
    Box(
        modifier
            .size(size)
            .clip(CircleShape)
            .background(MaterialTheme.colorScheme.surfaceContainerHighest),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            initialsOf(name),
            style = if (size > LARGE_PHOTO) MaterialTheme.typography.headlineSmall else MaterialTheme.typography.titleMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        if (photo != null) {
            AsyncImage(
                model = photo,
                contentDescription = null,
                imageLoader = images,
                contentScale = ContentScale.Crop,
                // A portrait is taller than wide, with the face near its top.
                alignment = Alignment.TopCenter,
                modifier = Modifier.matchParentSize(),
            )
        }
    }
}

/** "AP" for Al Pacino. */
internal fun initialsOf(name: String): String {
    val words = name.split(' ').filter { it.firstOrNull()?.isLetter() == true }
    return listOfNotNull(words.firstOrNull(), words.lastOrNull().takeIf { words.size > 1 }).joinToString("") { it.first().uppercase() }
}

/** The people who made a title as a row of faces that scrolls sideways. Each opens their page. */
@Composable
internal fun PeopleRow(
    people: List<TitlePerson>,
    images: ImageLoader,
    onOpen: (id: Int, name: String) -> Unit,
    modifier: Modifier = Modifier,
) {
    Column(modifier.padding(vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(
            stringResource(R.string.title_people),
            style = MaterialTheme.typography.titleMedium,
            modifier = Modifier.padding(horizontal = 16.dp),
        )
        LazyRow(contentPadding = PaddingValues(horizontal = 8.dp)) {
            // Someone can direct the film they are in, so the place in the row is the key.
            itemsIndexed(people, key = { index, _ -> index }, contentType = { _, _ -> PERSON }) { _, person ->
                Column(
                    Modifier
                        .clip(MaterialTheme.shapes.small)
                        .clickable { onOpen(person.id, person.name) }
                        .width(PERSON_CARD)
                        .padding(8.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    PersonPhoto(person.name, person.profilePath, images, PERSON_PHOTO)
                    Text(
                        person.name,
                        style = MaterialTheme.typography.labelLarge,
                        textAlign = TextAlign.Center,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                    val part = if (person.director) stringResource(R.string.person_director) else person.role
                    if (!part.isNullOrBlank()) {
                        Text(
                            part,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            textAlign = TextAlign.Center,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
            }
        }
    }
}

/** What TMDB's [department] makes a person. Keep in step with RoleOf in SearchPaletteViewModel.cs. */
@Composable
internal fun professionText(department: String?): String? = when (department) {
    null, "" -> null
    "Acting" -> stringResource(R.string.person_actor)
    "Directing" -> stringResource(R.string.person_director)
    "Writing" -> stringResource(R.string.person_writer)
    "Production" -> stringResource(R.string.person_producer)
    "Editing" -> stringResource(R.string.person_editor)
    else -> department
}

private val LARGE_PHOTO = 80.dp
private val PERSON_PHOTO = 72.dp
private val PERSON_CARD = 104.dp
private const val PERSON = "person"
