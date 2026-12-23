# Camera test reference

`astronaut.png` is the unmodified [scikit-image v0.23.2 photograph of astronaut Eileen Collins](https://github.com/scikit-image/scikit-image/blob/v0.23.2/skimage/data/astronaut.png) from NASA. The [source documentation](https://scikit-image.org/docs/stable/api/skimage.data.html#skimage.data.astronaut) lists it as public domain. SHA-256 is `88431cd9653ccd539741b555fb0a46b61558b301d4110412b5bc28b5e3ea6cb5`.

This fixture is only used in source-tree verification. The application, installers and portable ZIP files do not include the photograph. The test checks where camera smoothing changes pixels and that protected features stay sharp. It uses no camera, microphone, face identification or remote inference service.
