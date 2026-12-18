def spray_plane_vertices(width, height):
    if width <= 0 or height <= 0:
        raise ValueError("Spray image dimensions must be positive.")

    aspect = height / width
    return (
        (-0.5, 0.0, -aspect / 2),
        (0.5, 0.0, -aspect / 2),
        (0.5, 0.0, aspect / 2),
        (-0.5, 0.0, aspect / 2),
    )
